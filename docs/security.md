# Security

HauntOps is single-tenant and self-hosted. This page lists what protects an installation, what leaves the host, and the limits you should know about. Report a vulnerability privately to the maintainers rather than in a public issue.

## Network layout

| Service | Reachable from | Notes |
|---|---|---|
| web (Next.js) | `127.0.0.1:3000` on the host | The only service a browser talks to. `/api/*` is proxied to the API, so the session cookie stays same-origin and no CORS is configured. |
| api (ASP.NET Core) | `127.0.0.1:8080` on the host, and the web container | Published on localhost so collectors and alert sources on the host can send logs and webhooks. |
| postgres | `127.0.0.1:5432` on the host, and the API and worker | Bound to localhost. The password comes from `.env`. |
| worker | nothing (no ports) | Talks to PostgreSQL, the sandbox and, when configured, the model provider and GitHub. |
| sandbox | the worker only | On an `internal: true` network with no route to the internet or the host. See [sandbox.md](sandbox.md). |

Every port binds to `127.0.0.1`. To expose HauntOps to other machines, put a TLS-terminating reverse proxy in front of the web port, set `HAUNTOPS_SECURE_COOKIES=true`, and add `Strict-Transport-Security` at that proxy (HauntOps cannot know whether it is served over HTTPS, so it does not send HSTS itself).

Containers run as non-root users. The API, worker and web containers drop all Linux capabilities and set `no-new-privileges`. PostgreSQL keeps its capabilities because its entrypoint starts as root and then switches to the `postgres` user, but it also sets `no-new-privileges`. The sandbox is also read-only, with memory, CPU and process limits.

## Accounts and sessions

- Passwords are hashed with the ASP.NET Core Identity password hasher (PBKDF2). They must be at least 12 characters.
- The first administrator is created on `/setup` with `HAUNTOPS_SETUP_TOKEN`, compared in constant time. Setup closes once an administrator exists.
- The session cookie `hauntops.auth` is `HttpOnly`, `SameSite=Lax`, and `Secure` when the request is HTTPS or `HAUNTOPS_SECURE_COOKIES=true`. A session lasts 8 hours and renews while it is used.
- Every request re-checks the session against the database. A session ends when its user is deleted. Changing a password ends every other session of that user; the session that made the change gets a new cookie.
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
| `RateLimit__WebhookPerMinute` | 30 per minute | signed alert webhook | project and client address |

Browser requests reach the API from the web container, so the per-address sign-in limit is shared by all browser users; the default of 30 leaves room for a team signing in at once. Signing out is never limited. The per-account failure limit is what stops password guessing against one account. A locked account answers 429 with `Retry-After`, and unknown emails get the same answers as real ones, so the lock does not reveal which accounts exist. The lock also means someone who knows a user's email can keep that user from signing in for 15 minutes at a time. Limits are kept in memory and reset when the API restarts.

## Input limits

- Request bodies are limited to 1 MiB, except JSON log ingestion (2 MiB), OTLP logs (8 MiB) and the alert webhook (256 KiB). The API refuses an oversized body from its `Content-Length` with 413 and closes the connection, so a client that is still sending may see a connection reset instead. Through the web app's `/api` proxy the same request ends as a 500 from the proxy. In every case the API does not process the request.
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
- Project ingestion tokens are shown once and stored as SHA-256 hashes. Webhook signatures are compared in constant time. See [ingestion.md](ingestion.md).
- The model API key is read by the worker only and is sent only to the configured model endpoint in an `Authorization` header. The API reports the model mode (replay or live), never whether or which key is set.
- The API stores incidents and log records as received. The worker redacts secret-like values (private keys, cloud and GitHub tokens, JWTs, bearer tokens, credentials in URLs, `password=`/`token=` style assignments) before it builds evidence, events, error messages or prompts. Prompts wrap all retrieved text in untrusted-content delimiters, and the system prompt tells the model to treat it as data.
- The API does not log request bodies or headers.

## What leaves the host

Nothing, with the default settings (`HAUNTOPS_MODEL_MODE=replay`, no integrations).

| When | What is sent | Where |
|---|---|---|
| `HAUNTOPS_MODEL_MODE=live` | For triage: the incident title and description (redacted, wrapped as untrusted), reported severity, start time and service, and the names of the project's services. | The configured OpenAI-compatible endpoint (`HAUNTOPS_MODEL_ENDPOINT`, default `https://api.openai.com/v1`). |
| `HAUNTOPS_RECORD_RUNS=true` (live mode) | Nothing extra leaves the host. The same requests and responses are also written to `services/ai-worker/recordings` so they can be replayed later. Review recordings before you commit them. | Local disk |
| A GitHub repository with a token | Read-only API calls for the repository, commits and diffs, and tarball downloads of specific commits. | `api.github.com`, and `codeload.github.com` for tarballs (the token is not sent there) |
| Testing a Jira or GitHub connection | One read-only request. Slack is never test-called. | The integration's own host |
| An approved action | Exactly the payload shown on the approval, once. Nothing is sent without a recorded approval. See [approvals.md](approvals.md). | Jira or Slack |

Replay mode sends nothing. Its output is labelled "recorded run".

Detecting incidents from stored logs sends nothing off the host in any model mode: the detector reads and writes only PostgreSQL and calls no model. See [detection.md](detection.md).

## Audit

Proposed actions, decisions and executions, and changes to integrations, ingestion tokens and webhook secrets, are written to `audit_events`, which a database trigger makes append-only (UPDATE, DELETE and TRUNCATE are rejected). See [approvals.md](approvals.md).

## Known limits

- Rate limits and account locks are per API process and in memory.
- The ASP.NET Core data-protection keys that sign and encrypt session cookies are kept in the `hauntops_api_keys` volume, unencrypted, so anyone who can read Docker volumes can forge sessions. Deleting the volume signs everyone out.
- Secrets reach containers as environment variables, which anyone with access to the Docker daemon can read with `docker inspect`.
- The content security policy allows inline scripts and styles (see above).
