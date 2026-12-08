"""
Black-box security and end-to-end probe of a throwaway HauntOps stack. Run it through scripts/security-probe.ps1,
which starts a fresh standard-profile stack on its own ports: the probe runs first-run setup, so it needs an
installation with no administrator yet. Never point it at an installation that holds real data.

Usage: security-probe.py <api base> <web base> <setup token> <results.json>

It checks authentication, cross-project isolation (IDOR) on every project-scoped endpoint, owner-only actions,
CSRF, response headers, stored XSS, SQL-like input, SSRF guards on integration URLs, size limits, tokens, the
signed webhook, the Alertmanager and Grafana receivers, approvals, the audit trail, NUL characters and rate limits.
Every check records what was sent, what was expected and what came back. Exit code 1 if any check fails.
"""
from __future__ import annotations

import hashlib
import hmac
import json
import sys
import time
import uuid

import httpx

API, WEB, SETUP_TOKEN, OUT = sys.argv[1:5]
results: list[dict] = []
# Test passwords for this throwaway stack only; generated per run, never reused.
PW = "Pw-" + uuid.uuid4().hex


def check(cid: str, title: str, ok: bool, detail: str = "") -> bool:
    results.append({"id": cid, "title": title, "pass": bool(ok), "detail": detail[:400]})
    print(("PASS " if ok else "FAIL ") + cid + " " + title + ("" if ok else f"  [{detail[:200]}]"), flush=True)
    return ok


def client(**kw) -> httpx.Client:
    return httpx.Client(base_url=API, timeout=30, follow_redirects=False, **kw)


def login(email: str, password: str) -> httpx.Client:
    c = client()
    r = c.post("/api/v1/auth/login", json={"email": email, "password": password})
    assert r.status_code == 200, (email, r.status_code, r.text)
    return c


def status(r: httpx.Response) -> str:
    return f"{r.request.method} {r.request.url.path} -> {r.status_code}"


anon = client()

# ---------- Setup and accounts ----------
r = anon.get("/health")
check("SEC-01", "Health endpoint answers without a session and reveals only status", r.status_code == 200 and set(r.json()) == {"status", "database"}, r.text)
r = anon.post("/api/v1/setup", json={"token": "wrong-token", "email": "admin@test.invalid", "displayName": "Admin", "password": PW})
check("SEC-02", "First-run setup refuses a wrong setup token", r.status_code == 403, status(r))
r = anon.post("/api/v1/setup", json={"token": SETUP_TOKEN, "email": "admin@test.invalid", "displayName": "Admin", "password": "short"})
check("SEC-03", "Setup refuses a password under 12 characters", r.status_code == 400, status(r))
r = anon.post("/api/v1/setup", json={"token": SETUP_TOKEN, "email": "admin@test.invalid", "displayName": "Admin", "password": PW})
check("SEC-04", "Setup creates the first administrator", r.status_code in (200, 201), status(r))
r = anon.post("/api/v1/setup", json={"token": SETUP_TOKEN, "email": "admin2@test.invalid", "displayName": "Admin 2", "password": PW})
check("SEC-05", "Setup closes once an administrator exists", r.status_code == 409, status(r))
r = anon.post("/api/v1/auth/demo-login")
check("SEC-06", "Demo sign-in does not exist in the standard profile", r.status_code in (404, 405), status(r))

admin = login("admin@test.invalid", PW)
TEMP_PW = "Tmp-" + uuid.uuid4().hex  # what the administrator chooses; each user replaces it with PW at once
for name in ("alice", "bob", "carol", "dave"):
    r = admin.post("/api/v1/users", json={"email": f"{name}@test.invalid", "displayName": name, "password": TEMP_PW, "isAdmin": False})
    assert r.status_code in (200, 201), r.text
    first = login(f"{name}@test.invalid", TEMP_PW)
    r = first.post("/api/v1/auth/password", json={"currentPassword": TEMP_PW, "newPassword": TEMP_PW})
    if name == "alice":
        check("AUTH-must-change-same", "A temporary password cannot be 'changed' to itself", r.status_code == 400, status(r))
    r = first.post("/api/v1/auth/password", json={"currentPassword": TEMP_PW, "newPassword": PW})
    assert r.status_code == 204, (name, r.status_code, r.text)
r = admin.post("/api/v1/users", json={"email": "weak@test.invalid", "displayName": "weak", "password": "abc", "isAdmin": False})
check("SEC-07", "Administrators cannot create a user with a weak password", r.status_code == 400, status(r))
alice, bob, carol = login("alice@test.invalid", PW), login("bob@test.invalid", PW), login("carol@test.invalid", PW)

# A password an administrator chose only allows changing it, through the API too (not only the web app's redirect).
r = admin.post("/api/v1/users", json={"email": "erin@test.invalid", "displayName": "erin", "password": PW, "isAdmin": False})
assert r.status_code in (200, 201), r.text
erin = client()
assert erin.post("/api/v1/auth/login", json={"email": "erin@test.invalid", "password": PW}).status_code == 200
r = erin.get("/api/v1/projects")
check("AUTH-must-change", "A temporary password cannot use the API before it is changed", r.status_code == 403, status(r))
r = erin.post("/api/v1/account/api-keys", json={"name": "k", "scope": "write"})
check("AUTH-must-change-key", "A temporary password cannot create API keys", r.status_code == 403, status(r))

# ---------- Authentication ----------
for path in ("/api/v1/projects", "/api/v1/incidents", "/api/v1/approvals", "/api/v1/search?q=checkout", "/api/v1/dashboard", "/api/v1/auth/me"):
    r = client().get(path)
    check("AUTH-anon " + path, f"Anonymous GET {path} is refused", r.status_code == 401, status(r))
r = client().post("/api/v1/projects", json={"name": "anon"})
check("AUTH-anon-write", "Anonymous project creation is refused", r.status_code == 401, status(r))
forged = client(cookies={"hauntops.auth": "CfDJ8" + "A" * 300})
r = forged.get("/api/v1/projects")
check("AUTH-forged-cookie", "A forged session cookie is refused", r.status_code == 401, status(r))
for path in ("/api/v1/users", "/api/v1/admin/jobs"):
    r = alice.get(path)
    check("AUTH-admin " + path, f"Non-admin GET {path} is refused with 403", r.status_code == 403, status(r))
r = alice.post("/api/v1/users", json={"email": "evil@test.invalid", "displayName": "e", "password": PW, "isAdmin": True})
check("AUTH-admin-create", "Non-admin cannot create users (privilege escalation)", r.status_code == 403, status(r))
r = anon.post("/api/v1/auth/login", json={"email": "alice@test.invalid", "password": "wrong-password-xx"})
r2 = anon.post("/api/v1/auth/login", json={"email": "nobody@test.invalid", "password": "wrong-password-xx"})
check("AUTH-enum", "Wrong password and unknown account get the same answer", r.status_code == r2.status_code == 401 and r.json().get("detail") == r2.json().get("detail"), f"{r.status_code}/{r2.status_code}")

# Account lockout after repeated failures (default 10 per account per 15 minutes); dave is the victim account.
codes = [anon.post("/api/v1/auth/login", json={"email": "dave@test.invalid", "password": "wrong-password-xx"}).status_code for _ in range(12)]
r = anon.post("/api/v1/auth/login", json={"email": "dave@test.invalid", "password": PW})
check("AUTH-lockout", "An account is locked after repeated failed sign-ins, even with the right password", r.status_code == 429 and 429 in codes, f"codes={codes} final={r.status_code}")

# Session cookie flags
c = client()
r = c.post("/api/v1/auth/login", json={"email": "carol@test.invalid", "password": PW})
cookie = r.headers.get("set-cookie", "")
check("AUTH-cookie-flags", "Session cookie is HttpOnly and SameSite=Lax", "httponly" in cookie.lower() and "samesite=lax" in cookie.lower(), cookie[:200])

# Password change ends other sessions
other = login("carol@test.invalid", PW)
NEW_PW = PW + "-new"
r = carol.post("/api/v1/auth/password", json={"currentPassword": PW, "newPassword": NEW_PW})
check("AUTH-pw-change", "Password change succeeds with the current password", r.status_code in (200, 204), status(r))
r = other.get("/api/v1/auth/me")
check("AUTH-session-revoked", "Other sessions end after a password change", r.status_code == 401, status(r))
carol = login("carol@test.invalid", NEW_PW)
r = carol.post("/api/v1/auth/password", json={"currentPassword": "wrong-current-pw", "newPassword": PW + "x"})
check("AUTH-pw-wrong-current", "Password change refuses a wrong current password", r.status_code in (400, 401, 403), status(r))
lo = login("bob@test.invalid", PW)
lo.post("/api/v1/auth/logout")
r = lo.get("/api/v1/auth/me")
check("AUTH-logout", "Logout ends the session", r.status_code == 401, status(r))

# ---------- Fixtures: Alice owns project A, Carol is a member, Bob owns project B ----------
pa = alice.post("/api/v1/projects", json={"name": "Probe A (test data)"}).json()["id"]
pb = bob.post("/api/v1/projects", json={"name": "Probe B (test data)"}).json()["id"]
r = alice.post(f"/api/v1/projects/{pa}/members", json={"email": "carol@test.invalid", "role": "Member"})
assert r.status_code in (200, 201), r.text
svc = alice.post(f"/api/v1/projects/{pa}/services", json={"name": "billing"}).json()["id"]
ia = alice.post("/api/v1/incidents", json={"projectId": pa, "title": "Probe incident (test data)", "description": "d", "severity": "High"}).json()["id"]
ib = bob.post("/api/v1/incidents", json={"projectId": pb, "title": "Bob incident (test data)", "description": "d", "severity": "Low"}).json()["id"]
tok = alice.post(f"/api/v1/projects/{pa}/tokens", json={"name": "collector"}).json()
log_token, token_id = tok["value"], tok["token"]["id"]
whsec = alice.post(f"/api/v1/projects/{pa}/webhook-secret").json()["value"]
alert_token = alice.post(f"/api/v1/projects/{pa}/alert-token").json()["value"]
appr = carol.post(f"/api/v1/incidents/{ia}/approvals", json={"actionType": "slack.notify", "reason": "probe"})
check("E2E-propose", "A member can propose a Slack message", appr.status_code in (200, 201), status(appr))
approval_id = appr.json()["id"]

# ---------- IDOR / cross-project isolation: Bob (stranger) against project A ----------
reads = [
    f"/api/v1/projects/{pa}", f"/api/v1/projects/{pa}/members", f"/api/v1/projects/{pa}/services", f"/api/v1/projects/{pa}/tokens",
    f"/api/v1/projects/{pa}/webhook-secret", f"/api/v1/projects/{pa}/alert-token", f"/api/v1/projects/{pa}/integrations",
    f"/api/v1/projects/{pa}/audit", f"/api/v1/projects/{pa}/discovery",
    f"/api/v1/projects/{pa}/detection/settings", f"/api/v1/projects/{pa}/detection/status",
    f"/api/v1/incidents/{ia}", f"/api/v1/incidents/{ia}/evidence", f"/api/v1/incidents/{ia}/investigations", f"/api/v1/incidents/{ia}/report",
    f"/api/v1/incidents/{ia}/report.md", f"/api/v1/incidents/{ia}/approvals", f"/api/v1/incidents/{ia}/detections",
    f"/api/v1/search?q=probe&projectId={pa}",
]
for path in reads:
    r = bob.get(path)
    check("IDOR-read " + path.replace(pa, "{A}").replace(ia, "{IA}"), "Stranger read gets 404", r.status_code == 404, status(r))
writes = [
    ("PATCH", f"/api/v1/incidents/{ia}", {"status": "Resolved", "resolutionNote": "pwned"}),
    ("POST", f"/api/v1/incidents/{ia}/investigate", None),
    ("POST", f"/api/v1/incidents/{ia}/approvals", {"actionType": "slack.notify"}),
    ("POST", f"/api/v1/approvals/{approval_id}/approve", {}),
    ("POST", f"/api/v1/approvals/{approval_id}/reject", {"note": "x"}),
    ("POST", f"/api/v1/projects/{pa}/members", {"email": "bob@test.invalid", "role": "Owner"}),
    ("DELETE", f"/api/v1/projects/{pa}/members/{uuid.uuid4()}", None),
    ("POST", f"/api/v1/projects/{pa}/services", {"name": "x"}),
    ("DELETE", f"/api/v1/projects/{pa}/services/{svc}", None),
    ("POST", f"/api/v1/projects/{pa}/tokens", {"name": "steal"}),
    ("DELETE", f"/api/v1/projects/{pa}/tokens/{token_id}", None),
    ("POST", f"/api/v1/projects/{pa}/webhook-secret", None),
    ("DELETE", f"/api/v1/projects/{pa}/webhook-secret", None),
    ("POST", f"/api/v1/projects/{pa}/alert-token", None),
    ("DELETE", f"/api/v1/projects/{pa}/alert-token", None),
    ("PUT", f"/api/v1/projects/{pa}/integrations/slack", {"secret": "https://hooks.slack.com/services/T/B/x"}),
    ("DELETE", f"/api/v1/projects/{pa}/integrations/slack", None),
    ("POST", f"/api/v1/projects/{pa}/discover", None),
    ("PUT", f"/api/v1/projects/{pa}/detection/settings", {"enabled": True}),
    ("POST", f"/api/v1/projects/{pa}/logs", {"source": "x", "records": [{"timestamp": "2026-01-01T00:00:00Z", "level": "error", "service": "s", "message": "m"}]}),
    ("POST", "/api/v1/incidents", {"projectId": pa, "title": "inject", "description": "d", "severity": "Low"}),
]
for method, path, body in writes:
    r = bob.request(method, path, json=body) if body is not None else bob.request(method, path)
    check("IDOR-write " + method + " " + path.replace(pa, "{A}").replace(ia, "{IA}").replace(approval_id, "{AP}"), "Stranger write gets 404", r.status_code == 404, status(r))

# Lists never leak project A to Bob
for path, needle in (("/api/v1/projects", pa), ("/api/v1/incidents", ia), ("/api/v1/approvals", approval_id), ("/api/v1/search?q=probe", ia), ("/api/v1/dashboard", ia)):
    r = bob.get(path)
    check("IDOR-list " + path, "Stranger lists do not contain project A data", r.status_code == 200 and needle not in r.text, status(r))

# ---------- Member (not owner) privilege boundaries ----------
owner_only = [
    ("GET", f"/api/v1/projects/{pa}/tokens", None), ("POST", f"/api/v1/projects/{pa}/tokens", {"name": "x"}),
    ("GET", f"/api/v1/projects/{pa}/webhook-secret", None), ("POST", f"/api/v1/projects/{pa}/webhook-secret", None),
    ("GET", f"/api/v1/projects/{pa}/alert-token", None), ("POST", f"/api/v1/projects/{pa}/alert-token", None),
    ("GET", f"/api/v1/projects/{pa}/audit", None),
    ("PUT", f"/api/v1/projects/{pa}/integrations/slack", {"secret": "https://hooks.slack.com/services/T/B/x"}),
    ("PUT", f"/api/v1/projects/{pa}/detection/settings", {"enabled": True}),
    ("POST", f"/api/v1/approvals/{approval_id}/approve", {}),
    ("POST", f"/api/v1/projects/{pa}/members", {"email": "bob@test.invalid", "role": "Owner"}),
]
for method, path, body in owner_only:
    r = carol.request(method, path, json=body) if body is not None else carol.request(method, path)
    check("PRIV-member " + method + " " + path.replace(pa, "{A}").replace(approval_id, "{AP}"), "Member gets 403 on owner-only action", r.status_code == 403, status(r))
members = alice.get(f"/api/v1/projects/{pa}/members").json()
alice_id = next(m["userId"] for m in members if m["email"] == "alice@test.invalid")
r = carol.delete(f"/api/v1/projects/{pa}/members/{alice_id}")
check("PRIV-remove-owner", "A member cannot remove the owner", r.status_code == 403, status(r))
r = alice.delete(f"/api/v1/projects/{pa}/members/{alice_id}")
check("PRIV-last-owner", "The last owner cannot leave the project", r.status_code == 409, status(r))
r = carol.post("/api/v1/projects", json={"name": "Carol project (test data)", "origin": "Demo", "id": str(uuid.uuid4())})
check("MASS-project", "Extra fields (origin) in project creation are ignored", r.status_code == 201 and r.json().get("origin") == "Live", r.text[:200])

# ---------- CSRF ----------
r = alice.post("/api/v1/incidents", json={"projectId": pa, "title": "csrf", "description": "d", "severity": "Low"}, headers={"Sec-Fetch-Site": "cross-site"})
check("CSRF-cross-site", "A cross-site state change with a session is refused", r.status_code == 403, status(r))
r = alice.post("/api/v1/incidents", json={"projectId": pa, "title": "csrf", "description": "d", "severity": "Low"}, headers={"Sec-Fetch-Site": "same-site"})
check("CSRF-same-site", "A same-site (other port) state change with a session is refused", r.status_code == 403, status(r))
r = alice.post("/api/v1/incidents", content="projectId=x", headers={"Content-Type": "application/x-www-form-urlencoded"})
check("CSRF-form", "Form-encoded bodies are not accepted as JSON", r.status_code in (400, 415), status(r))

# ---------- Headers ----------
r = alice.get("/api/v1/projects")
h = {k.lower(): v for k, v in r.headers.items()}
check("HDR-api", "API sends nosniff, DENY framing, strict CSP and no-store",
      h.get("x-content-type-options") == "nosniff" and h.get("x-frame-options") == "DENY" and "default-src 'none'" in h.get("content-security-policy", "")
      and "no-store" in h.get("cache-control", ""), json.dumps({k: h.get(k) for k in ("x-content-type-options", "x-frame-options", "content-security-policy", "cache-control")}))
check("HDR-server", "API does not reveal its server software", "server" not in h, h.get("server", ""))
w = httpx.get(WEB + "/login", timeout=30)
wh = {k.lower(): v for k, v in w.headers.items()}
check("HDR-web", "Web app sends a content security policy and frame protection",
      "content-security-policy" in wh and ("frame-ancestors" in wh.get("content-security-policy", "") or wh.get("x-frame-options")), json.dumps({k: wh.get(k) for k in ("content-security-policy", "x-frame-options")}))
check("HDR-web-poweredby", "Web app does not send X-Powered-By", "x-powered-by" not in wh, wh.get("x-powered-by", ""))
r = anon.options("/api/v1/projects", headers={"Origin": "https://evil.test", "Access-Control-Request-Method": "POST"})
check("CORS", "No CORS grant for another origin", "access-control-allow-origin" not in {k.lower() for k in r.headers}, str(dict(r.headers))[:200])

# ---------- Stored XSS / untrusted text ----------
xss = '<img src=x onerror=alert(1)><script>alert(2)</script>'
r = alice.post("/api/v1/incidents", json={"projectId": pa, "title": xss, "description": xss, "severity": "Low"})
xid = r.json()["id"]
r = alice.get(f"/api/v1/incidents/{xid}")
check("XSS-json", "Script text is returned as JSON data, never as HTML", r.headers["content-type"].startswith("application/json"), r.headers["content-type"])
r = alice.get(f"/api/v1/incidents/{ia}/report.md")
check("XSS-report-md", "Markdown report is a download, not rendered (204 when no report yet)",
      r.status_code in (204, 404) or ("attachment" in r.headers.get("content-disposition", "") and r.headers.get("content-type", "").startswith("text/markdown")), status(r))
page = httpx.get(WEB + f"/incidents/{xid}", cookies=alice.cookies, timeout=30)
check("XSS-ssr", "Server-rendered incident page does not contain the raw script tag", "<script>alert(2)</script>" not in page.text, f"status={page.status_code}")

# ---------- Injection ----------
for q in ("' OR 1=1 --", "\" ; DROP TABLE incidents; --", "%' UNION SELECT password_hash FROM users --", "probe:* & !x", "\x00null"):
    r = bob.get("/api/v1/search", params={"q": q})
    check("SQLI-search " + repr(q)[:30], "Search treats SQL-like input as text (no 500, no leak)", r.status_code in (200, 400) and ia not in r.text and "AQAAAA" not in r.text, status(r))
for sort in ("title;DROP TABLE x", "createdAt desc, (select 1)", "../etc"):
    r = alice.get("/api/v1/incidents", params={"sort": sort})
    check("SQLI-sort " + sort[:20], "Unknown sort fields are rejected with 400", r.status_code == 400, status(r))
r = alice.get("/api/v1/incidents", params={"take": "100000"})
check("LIMIT-take", "Oversized page size is rejected", r.status_code == 400, status(r))
r = alice.get("/api/v1/incidents", params={"skip": "-1"})
check("LIMIT-skip", "Negative skip is rejected", r.status_code == 400, status(r))

# ---------- Input validation and size limits ----------
r = alice.post("/api/v1/projects", json={"name": "x", "repositoryUrl": "file:///etc/passwd"})
check("SSRF-repo-file", "Repository URL must be http(s) (file:// refused)", r.status_code == 400, status(r))
r = alice.post("/api/v1/projects", json={"name": "x", "repositoryUrl": "javascript:alert(1)"})
check("SSRF-repo-js", "javascript: repository URL refused", r.status_code == 400, status(r))
r = alice.put(f"/api/v1/projects/{pa}/integrations/jira", json={"secret": "t", "siteUrl": "http://169.254.169.254", "email": "a@test.invalid", "projectKey": "OPS"})
check("SSRF-jira", "Jira site must be an Atlassian Cloud host (metadata IP refused)", r.status_code == 400, status(r))
r = alice.put(f"/api/v1/projects/{pa}/integrations/jira", json={"secret": "t", "siteUrl": "https://evil.test/.atlassian.net", "email": "a@test.invalid", "projectKey": "OPS"})
check("SSRF-jira-path", "Jira host check cannot be fooled with a path", r.status_code == 400, status(r))
r = alice.put(f"/api/v1/projects/{pa}/integrations/slack", json={"secret": "https://hooks.slack.com.evil.test/services/x"})
check("SSRF-slack", "Slack webhook must be on hooks.slack.com", r.status_code == 400, status(r))
r = alice.put(f"/api/v1/projects/{pa}/integrations/not-a-kind", json={"secret": "x"})
check("INT-kind", "Unknown integration kinds get 404", r.status_code == 404, status(r))
r = alice.post("/api/v1/incidents", json={"projectId": pa, "title": "t" * 301, "description": "d", "severity": "Low"})
check("VAL-title", "Incident titles over 300 characters are refused", r.status_code == 400, status(r))
r = alice.post("/api/v1/incidents", json={"projectId": pa, "title": "t", "description": "d", "severity": "Apocalyptic"})
check("VAL-severity", "Unknown severity is refused", r.status_code == 400, status(r))
r = alice.post("/api/v1/incidents", content=b"{" + b"\"a\":1," * 300000 + b"\"b\":1}", headers={"Content-Type": "application/json"})
check("SIZE-default", "Bodies over 1 MiB are refused", r.status_code in (400, 413), status(r))
r = alice.patch(f"/api/v1/incidents/{ia}", json={"status": "Investigating"})
check("STATE-investigating", "Status cannot be set to Investigating by hand", r.status_code == 400, status(r))
r = alice.patch(f"/api/v1/incidents/{ia}", json={"status": "Resolved"})
check("STATE-resolve-note", "Resolving requires a note", r.status_code == 400, status(r))

# ---------- Log ingestion tokens ----------
lc = client(headers={"Authorization": f"Bearer {log_token}"})
batch = {"source": "probe", "records": [{"recordId": "p-1", "timestamp": "2026-12-01T00:00:00Z", "level": "error", "service": "billing", "message": "password=hunter2probe boom"}]}
r = lc.post(f"/api/v1/projects/{pa}/logs", json=batch)
check("TOK-ingest", "A project token ingests logs into its project", r.status_code == 200, status(r))
r = lc.post(f"/api/v1/projects/{pb}/logs", json=batch)
check("TOK-other-project", "A project token cannot write to another project", r.status_code == 401, status(r))
r = lc.get(f"/api/v1/projects/{pa}/members")
check("TOK-read", "A project token cannot read project data", r.status_code == 401, status(r))
r = lc.get("/api/v1/projects")
check("TOK-api", "A project token is not a session for the rest of the API", r.status_code == 401, status(r))
r = lc.post(f"/api/v1/projects/{pa}/logs", json={"source": "probe", "records": [{"timestamp": "2099-01-01T00:00:00Z", "level": "error", "service": "s", "message": "m"}]})
check("VAL-log-future", "Log records in the future are refused", r.status_code == 400, status(r))
r = lc.post(f"/api/v1/projects/{pa}/logs", json={"source": "probe", "records": [{"timestamp": "2026-12-01T00:00:00Z", "level": "loud", "service": "s", "message": "m"}]})
check("VAL-log-level", "Unknown log levels are refused", r.status_code == 400, status(r))
tokens_list = alice.get(f"/api/v1/projects/{pa}/tokens").text
check("TOK-not-returned", "Token values are never returned after creation", log_token not in tokens_list and whsec not in alice.get(f"/api/v1/projects/{pa}/webhook-secret").text and alert_token not in alice.get(f"/api/v1/projects/{pa}/alert-token").text, "")

# ---------- Signed alert webhook ----------
def signed(project: str, secret: str, body: bytes, ts: int | None = None, sig: str | None = None) -> httpx.Response:
    ts = ts or int(time.time())
    mac = "sha256=" + hmac.new(secret.encode(), f"{ts}.".encode() + body, hashlib.sha256).hexdigest()
    return anon.post(f"/api/v1/webhooks/alerts/{project}", content=body,
                     headers={"Content-Type": "application/json", "X-HauntOps-Timestamp": str(ts), "X-HauntOps-Signature": sig or mac})

body = json.dumps({"title": "Probe alert (test data)", "severity": "High", "idempotencyKey": "probe-1"}).encode()
r = signed(pa, whsec, body)
check("WH-signed", "A correctly signed alert creates an incident", r.status_code == 201, status(r))
r = signed(pa, whsec, body)
check("WH-dedupe", "Replaying the same delivery returns the first incident", r.status_code == 200 and r.json().get("duplicate") is True, r.text[:100])
answers = {signed(pa, "wrong", body).status_code, signed(pa, whsec, body, ts=int(time.time()) - 600).status_code,
           signed(str(uuid.uuid4()), whsec, body).status_code, signed(pa, whsec, body, sig="sha256=" + "0" * 64).status_code}
check("WH-reject", "Wrong secret, stale timestamp, unknown project and bad signature all get 401", answers == {401}, str(answers))
r = signed(pb, whsec, body)
check("WH-cross-project", "Project A's secret cannot create incidents in project B", r.status_code == 401, status(r))

# ---------- Native alert receivers ----------
am = {"version": "4", "alerts": [{"status": "firing", "fingerprint": "pf1", "startsAt": "2026-12-05T10:00:00Z",
                                  "labels": {"alertname": "ProbeAlert", "severity": "critical", "service": "billing"},
                                  "annotations": {"summary": "Probe firing alert (test data)"}}]}
for sender in ("alertmanager", "grafana"):
    r = anon.post(f"/api/v1/webhooks/alerts/{pa}/{sender}", json=am, headers={"Authorization": f"Bearer {alert_token}"})
    check(f"AR-{sender}", f"{sender} payload with the alert token opens an incident", r.status_code == 200 and r.json()["created"] == 1, r.text[:150])
r = anon.post(f"/api/v1/webhooks/alerts/{pa}/alertmanager", json=am, headers={"Authorization": f"Bearer {alert_token}"})
check("AR-dedupe", "A repeated Alertmanager notification opens no second incident", r.status_code == 200 and r.json()["duplicates"] == 1, r.text[:150])
for label, hdr, project in (("none", None, pa), ("log-token", log_token, pa), ("other-project", alert_token, pb), ("unknown-project", alert_token, str(uuid.uuid4()))):
    r = anon.post(f"/api/v1/webhooks/alerts/{project}/alertmanager", json=am, headers={"Authorization": f"Bearer {hdr}"} if hdr else {})
    check(f"AR-reject-{label}", f"Alert receiver refuses {label} with 401", r.status_code == 401, status(r))
r = client(headers={"Authorization": f"Bearer {alert_token}"}).post(f"/api/v1/projects/{pa}/logs", json=batch)
check("AR-not-log-token", "The alert token cannot ingest logs", r.status_code == 401, status(r))
r = anon.post(f"/api/v1/webhooks/alerts/{pa}/alertmanager", content=b"x" * (300 * 1024),
              headers={"Authorization": f"Bearer {alert_token}", "Content-Type": "application/json"})
check("AR-size", "Alert receiver bodies over 256 KB are refused", r.status_code in (400, 413), status(r))

# ---------- Approvals ----------
r = alice.post(f"/api/v1/approvals/{approval_id}/approve", json={"note": "probe"})
body_ok = r.status_code == 200 and "not executed" in r.text.lower()
check("APPR-not-configured", "Approving with no Slack integration records 'not executed', never success", body_ok, r.text[:200])
r = alice.post(f"/api/v1/approvals/{approval_id}/approve", json={})
check("APPR-once", "An approval cannot be decided twice", r.status_code == 409, status(r))
appr2 = carol.post(f"/api/v1/incidents/{ia}/approvals", json={"actionType": "jira.create_issue"}).json()["id"]
r = alice.post(f"/api/v1/approvals/{appr2}/reject", json={})
check("APPR-reject-note", "Rejecting requires a note", r.status_code == 400, status(r))
r = carol.post(f"/api/v1/incidents/{ia}/approvals", json={"actionType": "shell.exec"})
check("APPR-type", "Unknown action types are refused", r.status_code == 400, status(r))

# ---------- Audit ----------
audit = alice.get(f"/api/v1/projects/{pa}/audit").text
check("AUDIT-entries", "Audit trail records token, secret and approval events", all(a in audit for a in ("token.created", "webhook_secret.rotated", "alert_token.created", "approval")), audit[:300])
check("AUDIT-no-secrets", "Audit trail never contains credential values", log_token not in audit and whsec not in audit and alert_token not in audit, "")

# ---------- NUL characters (PostgreSQL text cannot store them) ----------
nul = "a\u0000b"
for label, call in (
    ("search", lambda: alice.get("/api/v1/search", params={"q": "ab\u0000cd"})),
    ("incident-title", lambda: alice.post("/api/v1/incidents", json={"projectId": pa, "title": nul, "description": "d", "severity": "Low"})),
    ("incident-description", lambda: alice.post("/api/v1/incidents", json={"projectId": pa, "title": "t", "description": nul, "severity": "Low"})),
    ("project-name", lambda: alice.post("/api/v1/projects", json={"name": nul})),
    ("service-name", lambda: alice.post(f"/api/v1/projects/{pa}/services", json={"name": nul})),
    ("token-name", lambda: alice.post(f"/api/v1/projects/{pa}/tokens", json={"name": nul})),
    ("member-email", lambda: alice.post(f"/api/v1/projects/{pa}/members", json={"email": nul, "role": "Member"})),
    ("resolution-note", lambda: alice.patch(f"/api/v1/incidents/{ia}", json={"status": "Resolved", "resolutionNote": nul})),
    ("approval-reason", lambda: carol.post(f"/api/v1/incidents/{ia}/approvals", json={"actionType": "jira.create_issue", "reason": nul})),
    ("log-message", lambda: lc.post(f"/api/v1/projects/{pa}/logs", json={"source": "probe", "records": [{"timestamp": "2026-12-01T00:00:00Z", "level": "error", "service": "s", "message": nul}]})),
    ("log-service", lambda: lc.post(f"/api/v1/projects/{pa}/logs", json={"source": "probe", "records": [{"timestamp": "2026-12-01T00:00:00Z", "level": "error", "service": nul, "message": "m"}]})),
    ("login-email", lambda: client().post("/api/v1/auth/login", json={"email": nul, "password": "x" * 12})),
    ("webhook-title", lambda: signed(pa, whsec, json.dumps({"title": nul, "severity": "Low"}).encode())),
    ("receiver-label", lambda: anon.post(f"/api/v1/webhooks/alerts/{pa}/alertmanager", headers={"Authorization": f"Bearer {alert_token}"},
        json={"alerts": [{"status": "firing", "fingerprint": "nul", "startsAt": "2026-12-05T10:00:00Z", "labels": {"alertname": nul, "k\u0000": "v"}}]})),
):
    r = call()
    check("NUL-" + label, f"A NUL character in {label} is refused or stripped, never a server error", r.status_code < 500, status(r))

# ---------- Rate limits ----------
burst = [anon.post(f"/api/v1/webhooks/alerts/{pa}/alertmanager", json=am, headers={"Authorization": "Bearer hopa_x"}).status_code for _ in range(40)]
check("RATE-webhook", "Alert receivers are rate limited per project and client (30/min default)", 429 in burst, f"429 count={burst.count(429)}")

# One client using up the sign-in limit must not lock out others (the API counts the X-Forwarded-For client), also
# through the web container, which passes the header on.
def login_burst(base: str, ip: str, n: int) -> list[int]:
    # A different unknown email each time, so the per-account lockout is not what answers 429 here. Sent in parallel:
    # each failed sign-in hashes a password, and one at a time they would spread over more than the one-minute window.
    from concurrent.futures import ThreadPoolExecutor

    def one(_: int) -> int:
        with httpx.Client(base_url=base, timeout=60) as c:
            return c.post("/api/v1/auth/login", json={"email": f"nobody-{uuid.uuid4().hex[:8]}@test.invalid", "password": "wrong-password-xx"},
                          headers={"X-Forwarded-For": ip}).status_code

    with ThreadPoolExecutor(max_workers=24) as pool:
        return list(pool.map(one, range(n)))

for label, base in (("api", API), ("web", WEB)):
    attacker = f"203.0.113.{10 if label == 'api' else 20}"
    burst = login_burst(base, attacker, 260)
    other = login_burst(base, f"198.51.100.{10 if label == 'api' else 20}", 1)[0]
    check(f"RATE-auth-per-client-{label}", f"One client exhausting the sign-in limit does not lock out another ({label})",
          429 in burst and other == 401, f"attacker 429s={burst.count(429)}, other={other}")

json.dump(results, open(OUT, "w", encoding="utf-8"), indent=1)
failed = [x for x in results if not x["pass"]]
print(f"\n{len(results)} checks, {len(failed)} failed")
sys.exit(1 if failed else 0)
