# Security

HauntOps is single-tenant and self-hosted. This page lists what protects an installation, what leaves the host, and the limits you should know about. Report a vulnerability privately to the maintainers rather than in a public issue.

## Network layout

| Service | Reachable from | Notes |
|---|---|---|
| web (Next.js) | `127.0.0.1:3000` on the host | The only service a browser talks to. `/api/*` is proxied to the API, so the session cookie stays same-origin and no CORS is configured. |
| api (ASP.NET Core) | `127.0.0.1:8080` on the host, and the web container | Published on localhost so collectors and alert sources on the host can send logs and webhooks. |
| postgres | `127.0.0.1:5432` on the host, and the API and worker | Bound to localhost. The password comes from `.env`. |
| worker | nothing (no ports) | Talks to PostgreSQL, the sandbox and, when configured, the model provider, the repository host, CI/CD, and log and metric sources (see [What leaves the host](#what-leaves-the-host)). |
| sandbox | the worker only | On its own network with no route to the internet and no address of the Docker host. This needs Docker Engine 28 or later: on version 26 or earlier the sandbox can reach services that listen on the host. See [Sandbox network](operations.md#sandbox-network) and [sandbox.md](sandbox.md). |
| caddy (only with the `https` profile) | every network interface, ports 80 and 443 | Serves HTTPS and forwards to the web container, `/api/*` included. |

By default every published port binds to `127.0.0.1`. The optional `https` profile is the exception: Caddy listens on ports 80 and 443 of every interface, so other machines can reach HauntOps through it. The other ports stay on `127.0.0.1`.

To expose HauntOps to other machines, use that profile ([Serve over HTTPS](operations.md#serve-over-https)) or put your own TLS-terminating reverse proxy in front of the web port. Set `HAUNTOPS_SECURE_COOKIES=true` either way. The profile's Caddy sends `Strict-Transport-Security`; add that header at your own proxy, because the app and the API do not send it.

Containers run as non-root users. The API, worker, web and sandbox containers drop all Linux capabilities and set `no-new-privileges`. PostgreSQL keeps its capabilities because its entrypoint starts as root and then switches to the `postgres` user, but it also sets `no-new-privileges`. The sandbox is also read-only, with memory, CPU and process limits.

## Accounts and sessions

- Passwords are hashed with the ASP.NET Core Identity password hasher (PBKDF2). They must be at least 12 characters.
- The first administrator is created on `/setup` with `HAUNTOPS_SETUP_TOKEN`, compared in constant time. Setup closes once an administrator exists.
- The session cookie `hauntops.auth` is `HttpOnly`, `SameSite=Lax`, and `Secure` when the request is HTTPS or `HAUNTOPS_SECURE_COOKIES=true`. A session lasts 8 hours and renews while it is used.
- Every request re-checks the session against the database. A session ends when its user is deleted or disabled. Changing a password ends every other session of that user; the session that made the change gets a new cookie. An administrator resetting a password, and **Sign out everywhere** in Settings, end every session of the user. Open live-update connections of that user are closed at the same time, and a member removed from a project stops receiving its live events on connections already open.
- A user created by an administrator, or whose password an administrator reset, must choose a new password before the app shows anything else. Administrators can disable accounts and grant or remove the administrator role; HauntOps always keeps one active administrator, and administrators cannot disable or demote themselves.
- Ten wrong passwords for one account lock it for 15 minutes for everyone, whatever address they come from (behind the web proxy every browser shares one address). Someone who knows an email address can therefore lock that account; that is the trade-off for stopping password guessing. A disabled account only learns it is disabled after the right password.
- Signing in and asking for a password reset take the same work whether or not the address has an account, so neither the answer nor how long it takes reveals who has one (see [known limits](#known-limits) for one thing that still can). Reset emails asked for on the sign-in page are sent in the background from a queue in memory. One asked for just before the API restarts can be lost and must be asked for again.
- After a session ends, the sign-in page returns to the page the user was on. It only follows paths on the same site, so a crafted `?next=` link cannot send anyone elsewhere.
- The `demo` profile adds a passwordless **Explore the demo** sign-in for a demo user whose data is labelled DEMO DATA. Use `HAUNTOPS_PROFILE=standard` for a real installation.

## Request forgery

Browsers only reach the API through the web app's origin. Cross-site requests are refused two ways:

1. `SameSite=Lax` keeps the session cookie off cross-site subrequests and form posts.
2. A Fetch Metadata check refuses any `POST`, `PUT`, `PATCH` or `DELETE` that carries the session cookie when the browser reports `Sec-Fetch-Site: cross-site` or `same-site`. "Same-site" includes other ports on the same host, which SameSite cookies treat as the same site. Clients that send no `Sec-Fetch-Site` header, such as collectors and scripts using project tokens, are not affected.

## Rate limits

| Limit | Default | Applies to | Keyed by |
|---|---|---|---|
| `HAUNTOPS_AUTH_RATE_LIMIT_PER_MINUTE` | 30 per minute | sign-in (password, code, single sign-on, demo), setup, password change, choosing a new password from a reset link, invitations, email change, two-step sign-in settings | client address |
| `RateLimit__RecoveryPerMinute` | 10 per minute | asking for a reset email | client address |
| `HAUNTOPS_LOGIN_FAILURES_PER_ACCOUNT` | 10 failures, then 15 minutes locked | sign-in | account email |
| `HAUNTOPS_ACTIONS_RATE_LIMIT_PER_MINUTE` | 60 per minute | starting investigations and discovery, retrying jobs, creating tokens and webhook secrets, saving and testing integrations and models, proposing and deciding actions, creating users | signed-in user |
| `RateLimit__LogSearchPerMinute` | 60 per minute | searching stored log records | signed-in user |
| `HAUNTOPS_EXPORTS_RATE_LIMIT_PER_MINUTE` | 10 per minute | exporting incidents and audit trails | signed-in user |
| `RateLimit__IngestPerMinute` | 60 per minute | JSON log and OTLP ingestion | project and client address |
| `RateLimit__WebhookPerMinute` | 30 per minute | signed alert webhook, Alertmanager and Grafana receivers | project and client address |

The `HAUNTOPS_*` limits are set in `.env`. `docker-compose.yml` does not pass the `RateLimit__*` ones on: to change one, add it to the API service's `environment`.

Browser requests reach the API through the web container. The API takes the client address from `X-Forwarded-For` (one hop, accepted only from loopback and private networks, where the web container runs), so behind the HTTPS profile's Caddy, or any proxy that sets that header, each client has its own sign-in budget and one script cannot lock everyone out. Without such a proxy the web port is only bound to `127.0.0.1` and all local browser users share one budget; the default of 30 leaves room for a team signing in at once. Requests for reset emails have their own budget and never use the sign-in one. `HAUNTOPS_TRUST_FORWARDED_FOR=false` ignores the header, for networks where untrusted machines share the private address ranges. Signing out is never limited. The per-account failure limit is what stops password guessing against one account. A locked account answers 429 with `Retry-After`, and unknown emails get the same answers as real ones, so the lock does not reveal which accounts exist. The lock also means someone who knows a user's email can keep that user from signing in for 15 minutes at a time. Limits are kept in memory and reset when the API restarts.

## Input limits

Request bodies may be gzip, deflate or Brotli compressed. The size limits below apply to the decompressed body, so a small compressed body that expands past its limit gets 413.


- Request bodies are limited to 1 MiB, except JSON log ingestion (2 MiB), OTLP logs (8 MiB) and the alert webhook and receivers (256 KiB). The API refuses an oversized body from its `Content-Length` with 413 and closes the connection, so a client that is still sending may see a connection reset instead. Through the web app's `/api` proxy the same request ends as a 500 from the proxy. In every case the API does not process the request. A body that has no `Content-Length` and turns out too large while being read also gets 413.
- PostgreSQL cannot store the NUL character (U+0000), so a request with a NUL in its query string, or a JSON body containing `\u0000`, is refused with 400 before any endpoint runs.
- Every endpoint validates field lengths and formats and answers invalid input with problem details (400). Examples: incident titles up to 300 characters and descriptions up to 20,000; at most 1,000 log records per request and 8,000 characters per message; at most 30 webhook labels.
- Repository URLs must be http(s). Addresses HauntOps sends credentials to have their own rules: see [Outbound requests](#outbound-requests).

## Outbound requests

Project owners and administrators choose some of the servers HauntOps calls, so a credential goes where they point it. These rules limit that:

- **Fixed hosts.** Jira sites must be `https://<site>.atlassian.net` and Slack webhooks must start with `https://hooks.slack.com/services/`. Azure DevOps and Azure Monitor addresses are built in. A `github.com` or `gitlab.com` repository is read from that service (`HAUNTOPS_GITHUB_API_BASE` in `.env` can replace GitHub's API address).
- **Servers an owner types in** (self-hosted GitLab, GitHub Enterprise Server, Prometheus, Loki, Elastic, Jenkins) can be any public host. They must use HTTPS. Private, loopback and link-local addresses are refused unless `HAUNTOPS_ALLOW_PRIVATE_HOSTS=true`. This is checked when the address is saved and again on every connection, against the address actually connected to, so a DNS change cannot get around it. A GitHub Enterprise API address must be on the repository's own server or its `api.` subdomain.
- **A saved credential does not follow a new address.** When the server of a Prometheus, Loki, Elastic or Jenkins integration changes, or the Jira site, the credential must be entered again. When a repository moves to another server, its token is deleted.
- **Model endpoints** are chosen by administrators only. They may use private addresses and, except for Bedrock and Vertex AI, plain HTTP, because a local model needs that. The checks above do not apply to them. A saved key is dropped when the provider changes, but not when only the endpoint changes: it then goes to the new endpoint.
- **SMTP and single sign-on servers** come from `.env`. SMTP requires TLS and the single sign-on authority must be an https address.

HauntOps does not follow redirects on calls to models and integrations. The one exception is GitHub's download of a commit: it is followed only to `codeload.github.com` (or the GitHub Enterprise server itself), without the token.

| Calls | Timeout |
|---|---|
| API: connection tests, Jira and Slack | 10 seconds |
| API: email (each SMTP step) | 10 seconds |
| API: model tests | 60 seconds |
| Worker: model calls | 60 seconds for each connect, send or read |
| Worker: repositories | 10 seconds to connect; 20 seconds for each read (30 for Azure DevOps) |
| Worker: logs, metrics and CI/CD | 10 seconds to connect, 30 seconds for each read; an answer still arriving after 60 seconds is dropped |

## Response headers

The web app sends, on every page:

- `Content-Security-Policy`: everything from the same origin, `object-src 'none'`, `frame-ancestors 'none'`, `form-action 'self'`. `script-src` and `style-src` allow `'unsafe-inline'` because Next.js inlines its bootstrap scripts. A nonce-based policy would remove that, but every page would then have to render per request.
- `X-Frame-Options: DENY`, `X-Content-Type-Options: nosniff`, `Referrer-Policy: same-origin`, `Cross-Origin-Opener-Policy: same-origin`, and a `Permissions-Policy` that turns off camera, microphone, geolocation, payment and USB.
- No `X-Powered-By` header.

API responses have `Content-Security-Policy: default-src 'none'; frame-ancestors 'none'`, `X-Frame-Options: DENY`, `X-Content-Type-Options: nosniff`, `Referrer-Policy: no-referrer`, `Cross-Origin-Resource-Policy: same-origin`, and `Cache-Control: no-store` unless an endpoint sets its own. Kestrel's `Server` header is off. Errors are problem details without stack traces. The developer exception page only appears when `ASPNETCORE_ENVIRONMENT=Development`, which Compose never sets.

## Secrets

- `.env` is git-ignored. `.env.example` holds only `CHANGE_ME` placeholders.
- Integration credentials and webhook signing secrets are encrypted with AES-256-GCM using `HAUNTOPS_ENCRYPTION_KEY`, bound to their integration or project. They are never returned by the API; the UI shows only the last four characters. See [integrations.md](integrations.md).
- Project ingestion tokens and alert tokens are shown once and stored as SHA-256 hashes. An alert token only delivers alerts and an ingestion token only delivers logs. Webhook signatures are compared in constant time. See [ingestion.md](ingestion.md).
- A model API key saved on the Settings page is encrypted the same way, never returned (only its last four characters), and removed from any error text a provider echoes back. A key given in `.env` is read by the worker only. Either is sent only to the configured model endpoint (`Authorization`, `x-api-key` or `api-key` header, depending on the provider). A Google Vertex AI key is never sent: it signs a request for an access token, and the endpoint gets that token. Only administrators can set the model endpoint, and the API sends the connection test to it.
- Model profile keys and two-step sign-in secrets are encrypted the same way, bound to their profile or account. The API needs a two-step secret to check codes and shows it only while the person sets it up.
- `HAUNTOPS_ENCRYPTION_KEY` can be replaced without losing stored credentials: see [Changing the encryption key](operations.md#changing-the-encryption-key).
- The API stores incidents and log records as received. The worker (and the API, for log text it shows directly) redacts secret-like values before it builds evidence, events, error messages or prompts: private keys; AWS, GitHub, GitLab, Slack, Google and model-provider tokens; Slack webhook URLs; JWTs; bearer credentials and Basic credentials in an `Authorization` header; signed-URL signatures; credentials in URLs; a `Pwd=` connection-string password; and any key whose name ends with password, secret, token, api key, access key, private key or credential (optionally followed by `_key` or `_value`), including environment-variable names (`DB_PASSWORD=`) and JSON keys (`"password": "…"`). Names that only contain such a word, like `tokens_used` or `csrf_token_valid`, are left readable. Redaction takes linear time, so a hostile log line cannot slow it down. Both implementations are pinned by the shared vectors in `testdata/detection-vectors.json`. Prompts wrap all retrieved text in untrusted-content delimiters, and the system prompt tells the model to treat it as data.
- The API does not log request bodies or headers.

## What leaves the host

Nothing, until someone connects a repository or an integration, or sets up a model, email, single sign-on or the `https` profile. The default settings (`HAUNTOPS_MODEL_MODE=replay`) do none of these. The table covers the running containers; building or pulling the images uses their registries.

The API and the worker make these calls. The web container only calls the API, and its pages load nothing from other sites.

| When | What is sent | Where |
|---|---|---|
| An investigation in live model mode (Settings page or `HAUNTOPS_MODEL_MODE=live`) | For triage: the incident title and description (redacted, wrapped as untrusted), reported severity, start time and service, and the names of the project's services. If a model cannot answer, the same request goes to the next fallback model. | The project's or the installation's model: OpenAI (default `https://api.openai.com/v1`), Anthropic, Azure OpenAI, Amazon Bedrock (`bedrock-runtime.<region>.amazonaws.com`), Google Vertex AI (`<region>-aiplatform.googleapis.com`), or the OpenAI-compatible server an administrator entered |
| An administrator tests a model or model profile | One small request asking for `{"ok": true}`, and a second one if the model refuses the first one's options. | The same model endpoint |
| Any call to Vertex AI | A token request signed with the service account's key. | The key's `token_uri`, normally `oauth2.googleapis.com` |
| Discovery or an investigation of a project with a repository, with or without a token | Read-only requests for commits, diffs and archives of specific commits: the repository, branch, commit ids and dates, and the token if one is saved. | GitHub (`api.github.com`, and `codeload.github.com` without the token), `gitlab.com`, `dev.azure.com`, or the project's own GitLab or GitHub Enterprise server |
| An investigation of a project with log sources | Read-only queries: the owner's query or index, service names, the time window and the credential. For Azure Monitor, first a sign-in with the client id and secret. | The project's Loki or Elastic server; `login.microsoftonline.com` and `api.loganalytics.io` for Azure Monitor |
| An investigation of a project with Prometheus | Read-only queries: the owner's PromQL, service names, the time window and the credential. | The project's Prometheus server |
| An investigation of a project with CI/CD | Read-only requests for runs: the repository or job names, the branch and time window (neither to Jenkins) and the credential, if any. | The repository's host for GitHub Actions, GitLab CI and Azure Pipelines; the project's Jenkins server |
| An owner tests an integration | One or two read-only requests with the credential (one per job for Jenkins). Slack is never test-called. | The integration's own host; also `login.microsoftonline.com` for Azure Monitor |
| An approved action | Exactly the payload shown on the approval. No proposed action is sent without a recorded approval. See [approvals.md](approvals.md). | Jira or Slack |
| Slack notifications, once a project owner turns them on | When an investigation finishes or fails: the incident title, project name and a link. **Sent automatically, with no approval for each message.** | The project's Slack webhook |
| Email notifications, once a person turns them on for themselves | When an investigation finishes or fails, an approval waits for them or a job used all its attempts: the incident title, project name, a short text and a link. Sent automatically. | The SMTP server in `HAUNTOPS_SMTP_HOST` |
| Account emails, when SMTP is set up | Password reset links, invitations, and email change confirmations and notices. | The same SMTP server |
| Someone signs in with single sign-on | The browser is sent to the provider. The API reads the provider's settings and signing keys, and exchanges the sign-in code with the client id and secret. | The provider in `HAUNTOPS_OIDC_AUTHORITY` |
| The `https` profile with a public name | Certificate requests for `HAUNTOPS_DOMAIN`. | A public certificate authority (Let's Encrypt) |

With auto-investigate on, a new incident starts its investigation, and the calls above, without a person.

`HAUNTOPS_RECORD_RUNS=true` (live mode) sends nothing extra. It also writes the model requests and responses to `services/ai-worker/recordings` so they can be replayed later. Review recordings before you commit them.

Replay mode calls no model. Its output is labelled "recorded run". The other calls in the table do not depend on the model mode.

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
- Password reset emails are sent one after another. Someone who already has an account can ask for a reset for another address and then for their own, and may guess from how late their own email arrives whether the other address has an account.
