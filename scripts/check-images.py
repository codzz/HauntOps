"""Checks a running demo stack end to end: signs in to the demo through the web app, investigates one demo incident and
expects it to complete with repository tests that ran in the sandbox. Used by .github/workflows/images.yml.

Usage: python3 scripts/check-images.py [http://127.0.0.1:3000]
"""

import json
import sys
import time
import urllib.request
from http.cookiejar import CookieJar

BASE = sys.argv[1] if len(sys.argv) > 1 else "http://127.0.0.1:3000"
# The Python demo incident: its tests need the sandbox's offline packages and finish in under a minute.
INCIDENT = "Stock reservations fail with KeyError"
DEADLINE_SECONDS = 420

opener = urllib.request.build_opener(urllib.request.HTTPCookieProcessor(CookieJar()))


def call(method: str, path: str):
    request = urllib.request.Request(f"{BASE}/api/v1{path}", method=method, data=b"" if method == "POST" else None)
    with opener.open(request, timeout=30) as response:
        body = response.read()
    return json.loads(body) if body else None


def main() -> int:
    call("POST", "/auth/demo-login")
    incidents = call("GET", "/incidents")["items"]
    incident = next((i for i in incidents if i["title"].startswith(INCIDENT)), None)
    if incident is None:
        print(f"No demo incident starts with '{INCIDENT}'.", file=sys.stderr)
        return 1
    investigation = call("POST", f"/incidents/{incident['id']}/investigate")["id"]
    deadline = time.monotonic() + DEADLINE_SECONDS
    while (state := call("GET", f"/investigations/{investigation}")["status"]) not in ("Completed", "Failed", "Cancelled"):
        if time.monotonic() > deadline:
            print(f"The investigation is still {state} after {DEADLINE_SECONDS} seconds.", file=sys.stderr)
            return 1
        time.sleep(3)
    runs = call("GET", f"/investigations/{investigation}/test-runs")
    ran = [r for r in runs if r["status"] in ("Passed", "Failed")]
    print(f"Investigation {state}; test runs: {[(r['runner'], r['role'], r['status']) for r in runs]}")
    if state != "Completed" or len(ran) < 2:
        print("Expected a completed investigation with tests run for two commits.", file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main())
