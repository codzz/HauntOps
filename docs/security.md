# Security

HauntOps is single-tenant and self-hosted. This page lists what protects an installation, what leaves the host, and the limits you should know about. Report a vulnerability privately to the maintainers rather than in a public issue.

## Network layout

| Service | Reachable from | Notes |
|---|---|---|
| web (Next.js) | `127.0.0.1:3000` on the host | The only service a browser talks to. `/api/*` is proxied to the API, so the session cookie stays same-origin and no CORS is configured. |
| api (ASP.NET Core) | `127.0.0.1:8080` on the host, and the web container | Published on localhost so collectors and alert sources on the host can send logs and webhooks. |
| postgres | `127.0.0.1:5432` on the host, and the API and worker | Bound to localhost. The password comes from `.env`. |
| worker | nothing (no ports) | Talks to PostgreSQL, the sandbox and, when configured, the model provider and GitHub. |
| sandbox | the worker only | On its own network with no route to the internet and no address of the Docker host. This needs Docker Engine 28 or later: on version 26 or earlier the sandbox can reach services that listen on the host. See [Sandbox network](operations.md#sandbox-network) and [sandbox.md](sandbox.md). |

Every port binds to `127.0.0.1`. To expose HauntOps to other machines, put a TLS-terminating reverse proxy in front of the web port, set `HAUNTOPS_SECURE_COOKIES=true`, and add `Strict-Transport-Security` at that proxy (HauntOps cannot know whether it is served over HTTPS, so it does not send HSTS itself).

Containers run as non-root users. The API, worker and web containers drop all Linux capabilities and set `no-new-privileges`. PostgreSQL keeps its capabilities because its entrypoint starts as root and then switches to the `postgres` user, but it also sets `no-new-privileges`. The sandbox is also read-only, with memory, CPU and process limits.

## Accounts and sessions

- Passwords are hashed with the ASP.NET Core Identity password hasher (PBKDF2). They must be at least 12 characters.
- The first administrator is created on `/setup` with `HAUNTOPS_SETUP_TOKEN`, compared in constant time. Setup closes once an administrator exists.
- The session cookie `hauntops.auth` is `HttpOnly`, `SameSite=Lax`, and `Secure` when the request is HTTPS or `HAUNTOPS_SECURE_COOKIES=true`. A session lasts 8 hours and renews while it is used.
- Every request re-checks the session against the database. A session ends when its user is deleted or disabled. Changing a password ends every other session of that user; the session that made the change gets a new cookie. An administrator resetting a password, and **Sign out everywhere** in Settings, end every session of the user. Open live-update connections of that user are closed at the same time, and a member removed from a project stops receiving its live events on connections already open.
- A user created by an administrator, or whose password an administrator reset, must choose a new password before the app shows anything else. Administrators can disable accounts and grant or remove the administrator role; HauntOps always keeps one active administrator, and administrators cannot disable or demote themselves.
- Ten wrong passwords for one account lock it for 15 minutes for everyone, whatever address they come from (behind the web proxy every browser shares one address). Someone who knows an email address can therefore lock that account; that is the trade-off for stopping password guessing. A disabled account only learns it is disabled after the right password.
- After a session ends, the sign-in page returns to the page the user was on. It only follows paths on the same site, so a crafted `?next=` link cannot send anyone elsewhere.
- The `demo` profile adds a passwordless **Explore the demo** sign-in for a demo user whose data is labelled DEMO DATA. Use `HAUNTOPS_PROFILE=standard` for a real installation.

## Request forgery

Browsers only reach the API through the web app's origin. Cross-site requests are refused two ways:

1. `SameSite=Lax` keeps the session cookie off cross-site subrequests and form posts.
2. A Fetch Metadata check refuses any `POST`, `PUT`, `PATCH` or `DELETE` that carries the session cookie when the browser reports `Sec-Fetch-Site: cross-site` or `same-site`. "Same-site" includes other ports on the same host, which SameSite cookies treat as the same site. Clients that send no `Sec-Fetch-Site` header, such as collectors and scripts using project tokens, are not affected.

## Rate limits

| Limit | Default | Applies to | Keyed by |
|---|---|---|---|
| `HAUNTOPS_AUTH_RATE_LIMIT_PER_MINUTE` | 30 per minute | sign-in, demo sign-in, setup, password change | client address |
| `HAUNTOPS_LOGIN_FAILURES_PER_ACCOUNT` | 10 failures, then 15 minutes locked | sign-in | account email |
| `HAUNTOPS_ACTIONS_RATE_LIMIT_PER_MINUTE` | 60 per minute | starting investigations and discovery, retrying jobs, creating tokens and webhook secrets, saving and testing integrations, proposing and deciding actions, creating users | signed-in user |
| `RateLimit__IngestPerMinute` | 60 per minute | JSON log and OTLP ingestion | project and client address |
| `RateLimit__WebhookPerMinute` | 30 per minute | signed alert webhook, Alertmanager and Grafana receivers | project and client address |

Browser requests reach the API through the web container. The API takes the client address from `X-Forwarded-For` (one hop, accepted only from loopback and private networks, where the web container runs), so behind the HTTPS profile's Caddy, or any proxy that sets that header, each client has its own sign-in budget and one script cannot lock everyone out. Without such a proxy the web port is only bound to `127.0.0.1` and all local browser users share one budget; the default of 30 leaves room for a team signing in at once. Requests for reset emails have their own budget (`RateLimit:RecoveryPerMinute`, default 10) and never use the sign-in one. `HAUNTOPS_TRUST_FORWARDED_FOR=false` ignores the header, for networks where untrusted machines share the private address ranges. Signing out is never limited. The per-account failure limit is what stops password guessing against one account. A locked account answers 429 with `Retry-After`, and unknown emails get the same answers as real ones, so the lock does not reveal which accounts exist. The lock also means someone who knows a user's email can keep that user from signing in for 15 minutes at a time. Limits are kept in memory and reset when the API restarts.

## Input limits

Request bodies may be gzip, deflate or Brotli compressed. The size limits below apply to the decompressed body, so a small compressed body that expands past its limit gets 413.


- Request bodies are limited to 1 MiB, except JSON log ingestion (2 MiB), OTLP logs (8 MiB) and the alert webhook and receivers (256 KiB). The API refuses an oversized body from its `Content-Length` with 413 and closes the connection, so a client that is still sending may see a connection reset instead. Through the web app's `/api` proxy the same request ends as a 500 from the proxy. In every case the API does not process the request. A body that has no `Content-Length` and turns out too large while being read also gets 413.
- PostgreSQL cannot store the NUL character (U+0000), so a request with a NUL in its query string, or a JSON body containing `\u0000`, is refused with 400 before any endpoint runs.
- Every endpoint validates field lengths and formats and answers invalid input with problem details (400). Examples: incident titles up to 300 characters and descriptions up to 20,000; at most 1,000 log records per request and 8,000 characters per message; at most 30 webhook labels.
- Repository URLs must be http(s). Jira sites must be `https://<site>.atlassian.net`, and Slack webhooks must start with `https://hooks.slack.com/services/`, so the server never sends a credential to an arbitrary address. Outbound calls have a 10-second timeout and do not follow redirects.

## Response headers

The web app sends, on every page:

- `Content-Security-Policy`: everything from the same origin, `object-src 'none'`, `frame-ancestors 'none'`, `form-action 'self'`. `script-src` and `style-src` allow `'unsafe-inline'` because Next.js inlines its bootstrap scripts. A nonce-based policy would remove that, but every page would then have to render per request.
- `X-Frame-Options: DENY`, `X-Content-Type-Options: nosniff`, `Referrer-Policy: same-origin`, `Cross-Origin-Opener-Policy: same-origin`, and a `Permissions-Policy` that turns off camera, microphone, geolocation, payment and USB.
- No `X-Powered-By` header.

API responses have `Content-Security-Policy: default-src 'none'; frame-ancestors 'none'`, `X-Frame-Options: DENY`, `X-Content-Type-Options: nosniff`, `Referrer-Policy: no-referrer`, `Cross-Origin-Resource-Policy: same-origin`, and `Cache-Control: no-store` unless an endpoint sets its own. Kestrel's `Server` header is off. Errors are problem details without stack traces. The developer exception page only appears when `ASPNETCORE_ENVIRONMENT=Development`, which Compose never sets.

## Secrets

- `.env` is git-ignored. `.env.example` holds only `CHANGE_ME` placeholders.
- Integration credentials (GitHub, Jira, Slack) and webhook signing secrets are encrypted with AES-256-GCM using `HAUNTOPS_ENCRYPTION_KEY`, bound to their integration or project. They are never returned by the API; the UI shows only the last four characters. See [integrations.md](integrations.md).
- Project ingestion tokens and alert tokens are shown once and stored as SHA-256 hashes. An alert token only delivers alerts and an ingestion token only delivers logs. Webhook signatures are compared in constant time. See [ingestion.md](ingestion.md).
- A model API key saved on the Settings page is encrypted the same way, never returned (only its last four characters), and removed from any error text a provider echoes back. A key given in `.env` is read by the worker only. Either is sent only to the configured model endpoint (`Authorization`, `x-api-key` or `api-key` header, depending on the provider). Only administrators can set the model endpoint, and the API sends the connection test to it.
- Model profile keys and two-step sign-in secrets are encrypted the same way, bound to their profile or account. The API needs a two-step secret to check codes and shows it only while the person sets it up.
- `HAUNTOPS_ENCRYPTION_KEY` can be replaced without losing stored credentials: see [Changing the encryption key](operations.md#changing-the-encryption-key).
- The API stores incidents and log records as received. The worker (and the API, for log text it shows directly) redacts secret-like values before it builds evidence, events, error messages or prompts: private keys; AWS, GitHub, GitLab, Slack, Google and model-provider tokens; Slack webhook URLs; JWTs; bearer credentials and Basic credentials in an `Authorization` header; signed-URL signatures; credentials in URLs; a `Pwd=` connection-string password; and any key whose name ends with password, secret, token, api key, access key, private key or credential (optionally followed by `_key` or `_value`), including environment-variable names (`DB_PASSWORD=`) and JSON keys (`"password": "…"`). Names that only contain such a word, like `tokens_used` or `csrf_token_valid`, are left readable. Redaction takes linear time, so a hostile log line cannot slow it down. Both implementations are pinned by the shared vectors in `testdata/detection-vectors.json`. Prompts wrap all retrieved text in untrusted-content delimiters, and the system prompt tells the model to treat it as data.
- The API does not log request bodies or headers.

## What leaves the host

Nothing, with the default settings (`HAUNTOPS_MODEL_MODE=replay`, no integrations).

| When | What is sent | Where |
|---|---|---|
| Live model mode (Settings page or `HAUNTOPS_MODEL_MODE=live`) | For triage: the incident title and description (redacted, wrapped as untrusted), reported severity, start time and service, and the names of the project's services. | The configured model endpoint: OpenAI (default `https://api.openai.com/v1`), Anthropic, Azure OpenAI, or the OpenAI-compatible server an administrator entered. |
| An administrator tests the model on the Settings page | One small request asking for `{"ok": true}`. | The configured model endpoint |
| `HAUNTOPS_RECORD_RUNS=true` (live mode) | Nothing extra leaves the host. The same requests and responses are also written to `services/ai-worker/recordings` so they can be replayed later. Review recordings before you commit them. | Local disk |
| A GitHub repository with a token | Read-only API calls for the repository, commits and diffs, and tarball downloads of specific commits. | `api.github.com`, and `codeload.github.com` for tarballs (the token is not sent there) |
| Testing a Jira or GitHub connection | One read-only request. Slack is never test-called. | The integration's own host |
| An approved action | Exactly the payload shown on the approval, once. Nothing is sent without a recorded approval. See [approvals.md](approvals.md). | Jira or Slack |

Replay mode sends nothing. Its output is labelled "recorded run".

Detecting incidents from stored logs sends nothing off the host in any model mode: the detector reads and writes only PostgreSQL and calls no model. See [detection.md](detection.md).

## Audit

Written to `audit_events`, which a database trigger makes append-only (UPDATE, DELETE and TRUNCATE are rejected):

- per project (owners read it on the project page): project created, changed and deleted; members added, removed, role changed; services; incidents created, edited and deleted; investigations started and cancelled; discovery runs; job retries; integrations; ingestion and alert tokens; webhook secrets; detection settings; proposed actions, decisions and executions;
- for the installation (administrators read it in Settings): sign-ins and failed sign-ins (the email as typed, never the password), first-run setup, users created and changed, password resets and changes, sign out everywhere, model settings, encryption key rotation, and everything that belonged to a project that was deleted.

See [approvals.md](approvals.md).

## Known limits

- Rate limits and account locks are per API process and in memory.
- The ASP.NET Core data-protection keys that sign and encrypt session cookies are kept in the `hauntops_api_keys` volume, unencrypted, so anyone who can read Docker volumes can forge sessions. Deleting the volume signs everyone out.
- Secrets reach containers as environment variables, which anyone with access to the Docker daemon can read with `docker inspect`.
- The content security policy allows inline scripts and styles (see above).
