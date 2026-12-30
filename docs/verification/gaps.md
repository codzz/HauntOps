# Gaps, bugs and improvements, 2026-12-06

A review of the code, the specs and the docs, looking for what a real user would hit, not only what the tests cover. Every item under **Bugs** and **Missing features** was checked in the code; the file and line are given. **Improvements** are suggestions.

Priority: **P1** blocks or misleads a normal user, **P2** a real gap with a workaround, **P3** polish.

## Status after the fixes (2026-12-06, updated 2026-12-30)

What was done about every finding below. **Fixed** means changed and covered by tests (API, worker or browser) unless the row says otherwise. **Partly** says what is still missing. **Not done** gives the reason.

| Finding | Status |
|---|---|
| B1, B2, B3 setup wizard | **Fixed.** A failed token stays on the step with the reason and a field for a new one; discovery only starts with a working token; URL and branch stay editable and Back works. Checked against real GitHub once (HTTP 401 for a wrong token). |
| B4 Integrations link | **Fixed** (`?projectId=`). |
| B5 keyless local models | **Fixed.** |
| B6 investigation label | **Fixed.** The worker writes the label of the model it actually used. |
| B7 approval reason | **Fixed.** |
| B8, R3 live updates after access ends | **Fixed.** A removed member's connections leave the project's groups; disabling, password reset or change and sign out everywhere close the user's connections. The test fails without the fix. |
| B9 gzip from the Collector | **Fixed.** Request decompression on every endpoint; limits apply after decompression (a 20 MB body compressed to a few KB gets 413). |
| B10 dark mode | **Fixed.** System, light or dark in the account menu. |
| B11 error pages | **Fixed.** |
| B12 sessions after sign-out | **Fixed** with **Sign out everywhere**. A plain sign-out still ends only that browser's session. |
| B13 account lockout by others | **Not changed.** A deliberate trade-off, now documented in `docs/security.md`. |
| B14 earlier investigations | **Fixed.** |
| B15 GitHub API address | **Fixed** (passed to API and worker). |
| M1, M2 model provider in the UI | **Fixed** for OpenAI, Anthropic (Messages API), Azure OpenAI, Amazon Bedrock (Bedrock API key, Converse API), Google Vertex AI (service account) and OpenAI-compatible servers (Gemini, OpenRouter, Ollama, vLLM, LM Studio). Bedrock with IAM access keys (SigV4) is not supported; Bedrock and Vertex are tested against fakes only. |
| M2a per-project model, fallback, cost | **Fixed.** Model profiles, up to five ordered fallbacks, a model per project, and tokens and cost per live call with reports (docs/models.md). No budgets or cost alerts, and no per-agent models. |
| M2b replay by default | **Partly.** Settings, System status and the incident page show the mode. Nothing on the incident page tells people to set up a model. |
| M3 edit and delete projects | **Fixed.** |
| M4 public repositories without a token | **Fixed** (0.3.0). Checked against `octocat/Hello-World` without a token. |
| M5 other repository hosts | **Fixed** (Phase 1): GitLab (gitlab.com and self-hosted), Azure DevOps and GitHub Enterprise Server per project, with connection tests and a private-address guard. Tested against fake APIs; not yet checked against real accounts. Bitbucket is still not supported. |
| M6 rename services | **Fixed** (0.3.0). |
| M7 user administration | **Fixed** (disable, administrator role, temporary password). |
| M8 forgot password, email | **Fixed** (Phase 5). With SMTP configured, people reset their own password from the sign-in page; without it, administrators copy a reset link from Settings (docs/accounts.md). |
| M9 members | **Fixed** (Phase 5): roles can be changed, and administrators invite people by email or link, optionally into a project. |
| M10 single sign-on, MFA | **Fixed** (Phase 5): OpenID Connect single sign-on, authenticator-app two-step sign-in with recovery codes, password reset and email change by email. Tested against a fake identity provider and a recording email sender; not yet checked against a real provider or SMTP server. Requiring MFA for everyone, passkeys and SAML are not done. |
| M11 own name and email | **Fixed** (Phase 5). The display name and the email address can be changed in Settings; a new address is confirmed by email (docs/accounts.md). |
| M12 edit and delete incidents | **Fixed.** |
| M13 cancel investigations | **Fixed.** |
| M14 assignee and comments | **Fixed** (0.3.0). |
| M15 resolved alerts | **Fixed.** |
| M16 auto-investigate | **Fixed** (0.3.0), per project, off by default. |
| M17 model-assisted hypotheses | **Not done.** |
| M18 save and test | **Fixed.** |
| M19 more action targets | **Not done.** |
| M20, R1 data retention | **Fixed** (logs after `HAUNTOPS_LOG_RETENTION_DAYS`, default 30; published live-update messages after a day; demo data kept). |
| M21 log browser | **Fixed** (0.6.0). |
| M22 metrics and alerts on failures | **Fixed.** Prometheus metrics at `/metrics` (token required) and notifications to administrators when a job is dead-lettered. |
| M23 exports and API keys | **Fixed.** Personal API keys (read or read-write, hashed, kept out of account and admin routes), CSV and JSON exports of incidents and audit trails, and report text editing with a revision history (docs/api.md). No project-scoped keys or OAuth clients. |
| M24 audit coverage | **Fixed.** Projects, members, services, incidents, investigations, discovery, job retries, users, sign-ins, model settings and key rotation are recorded; administrators read the installation trail. |
| M25 incident history | **Fixed.** |
| M26 second approver | **Fixed** (0.7.0), optional per project (docs/approvals.md). |
| M27 edit the outgoing text | **Partly** (0.7.0). The text can be edited before approval; a Jira issue's assignee, labels and priority cannot be set. |
| M28 retry a failed action | **Fixed** (0.3.0). |
| M29 hypothesis feedback | **Fixed** (0.3.0): verdicts and an accuracy widget. |
| M30 report formats, postmortem | **Fixed** (0.3.0 and Phase 7). A printable postmortem page (print or save as PDF), Markdown download, and report text that project members edit with every version kept (docs/api.md). The structured report (hypotheses, timeline) is not editable. |
| M31 compare investigations | **Not done.** |
| M32 new incident extras | **Partly.** A draft is kept across reloads and expired sessions; a project can investigate new incidents automatically (0.3.0). No attachments, and no choice per incident. |
| M33 incident list filters | **Fixed** (0.3.0): source, assignee and creation date. |
| M34 sandbox dependencies | **Fixed (Phase 4).** Python dependencies install from an offline wheelhouse; Jest, Vitest, Mocha, Go, Maven and Gradle runners use offline caches built into the image. Packages outside those sets are named in the run's limitations (docs/sandbox.md). |
| M35 OTLP protobuf and gRPC | **Not done.** |
| M36 search logs | **Fixed** (0.6.0). |
| M37 pull-based log sources | **Fixed** (Phase 2): Grafana Loki, Elastic and Azure Monitor are read at investigation time, and Prometheus metrics have their own stage. Tested against fake APIs; not yet checked against real accounts. CloudWatch is still not supported. |
| CI/CD deployment records | **Fixed** (Phase 3): GitHub Actions, GitLab CI, Azure Pipelines and Jenkins runs are read at investigation time and weighed by the analyst. Tested against fake APIs; not yet checked against real accounts. |
| M38 worker concurrency | **Fixed (Phase 4).** Several workers are safe and documented (`--scale worker=2`); the sandbox can run up to `SANDBOX_MAX_CONCURRENT` tests at once (default 1, because concurrent runs share one user and network; docs/sandbox.md explains the trade-off). |
| M39 change the password at first sign-in | **Fixed.** |
| M40 administrators and projects | **Fixed** (Phase 5): administrators list every project, can make an active user owner (audited on the project) and delete projects; the installation audit trail keeps deleted projects' history. |
| M41 limit project creation | **Not done.** |
| M42 session list | **Not done** (Sign out everywhere covers the urgent case). |
| M43 notifications | **Fixed.** Notification bell with browser notifications while the app is open, optional email and per-project Slack. No push to closed browsers. |
| M44 project list paging, shortcuts, languages | **Partly.** The project list can be filtered and sorted, and Ctrl/Cmd+K opens the search. No paging; English only. |
| M45 HTTPS | **Fixed.** `docker compose --profile https up -d` (Caddy), checked in CI with a local certificate. A public certificate was not part of the check. |
| M46 images, releases, Helm | **Partly.** Published images (0.7.0), an install from one file (0.8.0) and a lighter sandbox (0.8.2). No Helm chart. |
| M47 CI scanning | **Partly.** Dependabot and CodeQL run on GitHub and pass (checked 2026-12-06); ruff and a type checker are still not in CI. |
| M48 scheduled backups | **Fixed.** `scripts/backup.sh` and `scripts/restore.sh`, checked in CI by a wipe-and-restore round trip; scheduling examples in `docs/operations.md`. No off-site upload. |
| M49 OpenAPI | **Fixed.** |
| R2 undeliverable live updates | **Fixed.** Retried with backoff (20 tries), counted on System status and in metrics, and retried by administrators. |
| R4 repository URLs | **Fixed.** |
| R5 note kept on reopen | **Fixed.** |
| R6 repositories over 50 MB | **Not done.** |
| R7 double submits | **Fixed** (409 instead of 500; tested with parallel requests, the race itself was not reproduced before the fix). |
| R8 change member roles | **Fixed.** |
| R9 log selection on busy projects | **Fixed.** The test fails with the old order. |
| R10 adjustable window | **Not done.** |
| R11 status after an investigation | **Not a bug** on re-check: only Investigating goes back to Open. |
| R12 encryption key rotation | **Fixed.** |
| R13 Jira Server, Slack bot | **Not done.** |
| R14 inline scripts in the CSP | **Not done** (documented trade-off). |
| R15 NUL in docs/security.md | **Fixed.** |
| R16 sign-in returns to the page | **Fixed** (also for the server-side redirect). |
| R17 small screens | **Not done** (not checked on a phone). |
| R18 accessibility audit | **Not done.** |
| R19 long JSON messages | **Fixed.** |
| R20 OTLP partial success | **Fixed.** |
| R21, R22 .NET 10 | **Fixed.** |
| R23 system status | **Fixed.** |
| R24 version and changelog | **Fixed** (`CHANGELOG.md`, version 0.2.0 in API, worker and web). Migrations still run on start without an automatic backup. |
| R25 demo shows no AI output | **Not done.** Needs a model key to record runs. |
| R26 open spec tasks | **Partly.** The GitHub CI run passes (2026-12-06), and reading a real public GitHub repository without a token was checked, as was a run against real GitHub and Jira (0.1.0); Slack and a private GitHub repository still need real accounts. |
| R27 stale versions doc | **Fixed** for .NET. |

## Bugs

| # | P | Area | What happens | Where |
|---|---|---|---|---|
| B1 | P1 | Project setup | A wrong GitHub token cannot be fixed in the wizard. After "Create project" the token is saved and tested, then the wizard moves to Discovery and only shows "check failed". There is no field to enter a new token and retry; the user has to find the Integrations page. | `apps/web/src/app/(app)/projects/new/page.tsx:86-99` |
| B2 | P1 | Project setup | Discovery starts even when the token test failed. `integration` is set whatever the test result, so the check `created.repositoryKind === "GitHub" && integration` is true, and a discovery run is queued that fails with "GitHub rejected the token". The summary then says "Discovery: started". | `projects/new/page.tsx:70`, `:95` |
| B3 | P1 | Project setup | A typo in the repository URL or branch cannot be fixed. Once the project exists, both fields and the Back button are disabled, and there is no API or page to edit a project afterwards (see M3). The only way out is a new project. | `projects/new/page.tsx:133`, `:138`, `:161` |
| B4 | P2 | Integrations | The project's "Add a GitHub token on the Integrations page" hint lands on the first project in the list, not this one. The page ignores `?projectId=` and always starts on the first project. | `apps/web/src/app/(app)/integrations/page.tsx:49` |
| B5 | P2 | Model | A local model with no key (Ollama, vLLM, LM Studio) is refused: live mode requires `HAUNTOPS_MODEL_API_KEY`. The README says Ollama works, but only if you set a dummy key. | `services/ai-worker/hauntops_worker/models/provider.py:110` |
| B6 | P2 | Model | An investigation is labelled "Live" even when live mode is misconfigured. The API picks the label from its own `HAUNTOPS_MODEL_MODE`; the worker then uses a provider that fails every call. The label should come from the worker's real result. | `services/api/HauntOps.Api/Investigations/InvestigationEndpoints.cs:24` |
| B7 | P2 | Approvals | The reason on every proposed action is hard-coded to "Share the investigation result." The user cannot say why they want the Jira issue or Slack message. | `apps/web/src/components/approvals.tsx:204` |
| B8 | P3 | Live updates | A removed member keeps getting a project's live investigation events on an open tab until it reconnects (from the security probe). | `services/api/HauntOps.Api/Realtime/InvestigationHub.cs` |

## Missing features

### Model providers (your first example)

| # | P | Gap |
|---|---|---|
| M1 | P1 | **The model can only be set in `.env`.** The Integrations page only shows "Mode: Recorded replay / Live". No page to choose a provider, enter a key, pick a model or test the connection. The worker reads the settings once at start, so every change needs a restart. |
| M2 | P1 | **Only OpenAI-style APIs work.** The live provider always posts to `<endpoint>/chat/completions` with a Bearer key and `response_format: json_object`. That excludes or breaks: Anthropic's own API (`/v1/messages`, `x-api-key`), Azure OpenAI (`api-key` header, deployment URL, `api-version`), AWS Bedrock (SigV4 signing), Google Vertex (OAuth), and OpenAI-compatible servers that reject `response_format`. |
| M2a | P2 | One model for the whole installation: no per-project choice, no fallback model when the first one fails, no usage or cost shown per investigation. |
| M2b | P2 | A new standard install runs in replay mode, so a real incident gets no model triage at all. The incident page only lists it as a limitation; nothing tells the user to configure a model. |

**Suggested design:** a "Model provider" card for administrators in Settings, with presets (OpenAI, Anthropic, Azure OpenAI, Google Gemini, Ollama, OpenRouter, any OpenAI-compatible), fields that change with the preset, **Save** and **Test connection** (one short call that checks the reply is JSON). Store the key encrypted with the existing `SecretProtector`, the same way integration credentials are stored. The worker reads the active setting from the database before each job, so no restart is needed. `.env` stays as the default for installations that want the key kept out of the database. Add a native Anthropic adapter beside the OpenAI-compatible one. Leave Bedrock and Vertex for later.

### Projects

| # | P | Gap |
|---|---|---|
| M3 | P1 | **Projects cannot be edited or deleted.** The API has only create, list and get (`ProjectEndpoints.cs`). Name, description, repository URL and default branch are fixed forever; test projects pile up. |
| M4 | P2 | **Public GitHub repositories still need a token.** Without a stored token the worker refuses to open the repository (`repos/__init__.py:41-50`). Public repositories could be read anonymously, at GitHub's lower rate limit. |
| M5 | P2 | Only GitHub and the demo's local repositories. No GitLab, Bitbucket, Azure DevOps or GitHub Enterprise per project (the GitHub API address is one setting for the whole installation). |
| M6 | P3 | Services can be added and deleted but not renamed or edited. |

### Users and access

| # | P | Gap |
|---|---|---|
| M7 | P1 | **The Users table is read-only.** An administrator cannot disable or delete a user, reset a forgotten password, or make someone an administrator or remove that role. The API has only list and create. |
| M8 | P2 | No "forgot password" and no email at all (there is no mail setting). A user who forgets their password depends on an administrator, who has no reset button (M7). |
| M9 | P2 | Project owners can only add people who already have an account, and cannot change a member's role (only remove and add again). No invitations. |
| M10 | P3 | No single sign-on (OIDC, SAML, GitHub login) and no multi-factor sign-in. Expected by teams that self-host. |
| M11 | P3 | A user cannot change their own display name or email. |

### Incidents and investigations

| # | P | Gap |
|---|---|---|
| M12 | P2 | Title and description cannot be changed after an incident is created, and incidents cannot be deleted. Only status, severity, service and resolution note can change. |
| M13 | P2 | A running investigation cannot be cancelled (there is no Cancelled status). In live mode it keeps spending tokens and sandbox time. |
| M14 | P2 | No assignee and no comments or notes, so the team cannot hand an incident over or record what they tried. Statuses are only Open, Investigating, Resolved. |
| M15 | P2 | When Alertmanager or Grafana says an alert is resolved, the incident stays open; resolved alerts are only counted as ignored (`AlertPayload.cs:92`). |
| M16 | P3 | Auto-investigate on new incidents is planned (README, issue #2) but not built. |
| M17 | P3 | Only triage uses the model. Hypotheses, the critic and the report are rule-based. This is by design and documented, but a stronger model-assisted hypothesis step is the biggest product upgrade available. |

### Integrations and data

| # | P | Gap |
|---|---|---|
| M18 | P2 | Saving an integration does not test it. You save, then click **Test connection**. One "Save and test" button would remove a step and catch wrong tokens at once. |
| M19 | P2 | No Microsoft Teams, Discord, PagerDuty, Opsgenie or generic outgoing webhook; only Jira and Slack can receive approved actions. |
| M20 | P2 | Stored logs are never deleted. There is no retention setting, so the logs table grows forever. |
| M21 | P3 | No page to browse raw logs. They are only reachable through search and evidence. |
| M22 | P3 | No Prometheus-style metrics from the API or worker, and no notification when a job is dead-lettered. |
| M23 | P3 | No export of incidents or the audit trail (CSV or JSON), and no scoped API keys for scripts. Today only the browser session can use the API. |

## Second pass

A second, deeper read of the incident pages, sign-in, audit, log ingestion, the worker, the sandbox, the web shell and deployment.

### More bugs

| # | P | Area | What happens | Where |
|---|---|---|---|---|
| B9 | P1 | Log ingestion | **The documented Collector setup fails.** The Collector's OTLP/HTTP exporter README says "By default `gzip` compression is enabled", and the API source has no request decompression (`UseRequestDecompression` appears nowhere in `services/api`), so a gzipped JSON body is read as invalid JSON. The example in the docs does not set `compression: none`. It also uses the name `otlphttp`, which the Collector now calls a deprecated alias of `otlp_http`. Fix: `UseRequestDecompression()` in the API and a docs update. Confirmed against the Collector README on 2026-12-06; not yet run against a live Collector. | `Logs/LogEndpoints.cs:59`, `Program.cs` (no decompression), `docs/ingestion.md:21-27` |
| B10 | P2 | Web | **Dark mode is dead code.** `globals.css` defines a full `.dark` theme, but nothing ever adds the `dark` class: no toggle, no system-preference check, no theme library. | `apps/web/src/app/globals.css:5`, `:97` |
| B11 | P2 | Web | No `not-found.tsx` and no `error.tsx` in the app. A wrong URL shows Next.js's unbranded 404, and an exception while rendering a page shows the framework's error screen with no way back. | `apps/web/src/app/` |
| B12 | P2 | Sign-in | Signing out only deletes the cookie in that browser. A copied cookie stays valid for up to 8 hours, renewed on every use, because the session stamp only changes on a password change. There is no "sign out of all devices". | `Auth/AuthEndpoints.cs` (logout), `Program.cs:78-79` |
| B13 | P2 | Sign-in | Anyone who knows an email address can lock that account, including the administrator: 10 wrong passwords lock it for 15 minutes for everyone, and a script can repeat that forever. A known trade-off of locking per account; it needs a softer rule, such as slowing down instead of locking, or locking per account and address. | `Program.cs:63-64`, `Auth/LoginThrottle.cs` |
| B14 | P3 | Incidents | Only the latest investigation can be viewed. Earlier runs, their evidence and their reports are unreachable from the UI, although the API lists them and the report endpoint accepts `investigationId`. | `apps/web/src/components/incident-workspace.tsx:197-199` |
| B15 | P3 | Deployment | `HAUNTOPS_GITHUB_API_BASE` is not passed to the worker in `docker-compose.yml`, so GitHub Enterprise needs a compose edit, not just a `.env` change. | `docker-compose.yml:71-89` |

### Audit and accountability

| # | P | Gap |
|---|---|---|
| M24 | P1 | **Most changes are not audited.** The audit trail records 12 kinds of action, all about approvals, integrations, tokens and detection settings. Nothing is recorded when someone adds or removes a project member (a permission change), creates a project, adds or removes a service, creates, resolves, reopens or re-rates an incident, starts an investigation or discovery, creates a user, or retries a dead-lettered job. Sign-ins and failed sign-ins are not recorded anywhere either. The spec (approval-audit R3) only asks for approvals and credentials, so this is a spec gap as much as a code gap. |
| M25 | P2 | An incident has no activity history in the UI. Resolving and reopening are stored as incident events (`incident.resolved`, `incident.reopened`), but no page shows them, because the timeline only shows one investigation's events. Severity and service changes are not stored at all. Members cannot see any history: the project audit is for owners only. *(Corrected in the ten-pass review: the first version said resolving was not recorded.)* |
| M26 | P2 | One owner can propose an action and approve it themselves. There is no option to require a second person. |
| M27 | P2 | The text of a Jira issue or Slack message cannot be edited before proposing it, and Jira issue fields (assignee, labels, priority) cannot be set. |
| M28 | P3 | A failed action cannot be retried from its approval. A new proposal and a new approval are needed. |

### Investigations and reports

| # | P | Gap |
|---|---|---|
| M29 | P2 | No feedback on hypotheses ("this was the cause", "wrong"). So there is no accuracy figure for the investigator and nothing that improves later runs. The eval harness planned in AGENT.md needs this data. |
| M30 | P2 | The report can only be downloaded as Markdown. No PDF or printable page, no postmortem template (impact, timeline, action items), no editing before it is shared, and no read-only link for someone outside the project. |
| M31 | P3 | Two investigations of the same incident cannot be compared. |
| M32 | P3 | New incident: no attachments (a log file, a stack trace file, a screenshot), and no "start the investigation now" option. |
| M33 | P3 | Incident list: no date range, no source filter (manual, webhook, Alertmanager, detected), no text filter inside the list, no bulk resolve, no saved views. |

### Test sandbox

| # | P | Gap |
|---|---|---|
| M34 | ~~P1~~ **Fixed (Phase 4)** | **Tests of most real repositories cannot run.** Python gets only the standard library and pytest, so any project with dependencies fails at import. .NET can only use packages built into the sandbox image. There is no runner for Node (Jest, Vitest), Go or Java. In practice "HauntOps runs your tests" works for the demo repositories. Options: install dependencies from a lock file through a vetted mirror or cache, or let the owner build a per-project sandbox image. |

### Logs and search

| # | P | Gap |
|---|---|---|
| M35 | P2 | Only OTLP/HTTP with JSON. Protobuf (the default of most OpenTelemetry SDKs and the Collector) gets 415, and gRPC (port 4317) is not offered. |
| M36 | P2 | Search covers incidents and evidence, not the stored log records. |
| M37 | P3 | No log sources beyond push: Loki, Elasticsearch, CloudWatch and Azure Monitor cannot be queried at investigation time (the Integrations page lists them as planned). |

### Worker and scale

| # | P | Gap |
|---|---|---|
| M38 | P2 | One worker does one thing at a time: an investigation (up to 10 minutes, with two test runs) holds up discovery and log detection for every project. Compose starts one worker and there is no concurrency setting. Several worker containers would work, but nothing documents it. |

### Users, admin and access

| # | P | Gap |
|---|---|---|
| M39 | P2 | A user created by an administrator is not asked to change the initial password at first sign-in. |
| M40 | P2 | Administrators cannot see or manage projects they are not members of. A project whose owners are all gone cannot be recovered from the UI. |
| M41 | P3 | Any user can create projects; it cannot be limited to administrators. |
| M42 | P3 | No list of a user's active sessions. |

### Web app

| # | P | Gap |
|---|---|---|
| M43 | P2 | No notifications inside the app: no bell, no browser notification and no tab-title change when an investigation finishes or an approval is waiting. The Approvals menu item shows no pending count. |
| M44 | P3 | The project list is neither paged nor filtered. No keyboard shortcuts. English only. |

### Deployment and engineering

| # | P | Gap |
|---|---|---|
| M45 | P2 | No HTTPS setup: no bundled TLS proxy and no guide, only the `HAUNTOPS_SECURE_COOKIES` switch. Self-hosters will run it over plain HTTP. |
| M46 | P2 | No published container images and no release workflow; every install builds from source. No Helm chart or Kubernetes manifests. |
| M47 | P2 | CI has no dependency or code scanning (no Dependabot, no CodeQL) and does not run ruff or a type checker on the worker. |
| M48 | P3 | Backups are a manual procedure in `docs/operations.md`; there is no scheduled backup. |
| M49 | P3 | No OpenAPI description of the API, so people writing scripts and integrations have to read the code. |

## Ten-pass review

Ten passes, each from a different angle. Every finding was checked in the code, or in the vendor's own documentation where an outside fact matters (Collector defaults, .NET support dates). Where a claim was not run end to end, the row says so.

| Pass | Angle | Result |
|---|---|---|
| 1 | Re-check every earlier finding | All confirmed. B9 upgraded from "probably" to confirmed; M25 corrected (resolve and reopen are stored, just not shown); B8 widened (R3 below). |
| 2 | Database schema and data lifecycle | R1–R3 |
| 3 | API contracts and validation | R4–R6 |
| 4 | Concurrency and races | R7–R8 |
| 5 | Worker pipeline correctness | R9–R11 |
| 6 | Security beyond the probe | R12–R15 |
| 7 | Web UX, accessibility, mobile | R16–R18 |
| 8 | Log ingestion and detection edge cases | R19–R20 |
| 9 | Configuration, operations, upgrades | R21–R24 |
| 10 | Docs and specs compared with the code | R25–R27 |

### Findings

| # | P | Pass | Finding | Where |
|---|---|---|---|---|
| R1 | P2 | 2 | **The outbox and event tables grow forever.** Published outbox rows are never deleted (the publisher only reads `published_at IS NULL`), and every investigation adds dozens of `incident_events` rows. With M20 (logs never deleted), nothing in the database is ever cleaned up. | `Realtime/OutboxPublisher.cs:70`, `database/schema.sql` |
| R2 | P2 | 2 | **Messages that fail to publish are dropped silently.** Outbox rows that reach the attempt limit are never published and nothing reports it, so live updates for those events are lost without a trace. | `Realtime/OutboxPublisher.cs:70` |
| R3 | P2 | 2, 6 | **Open live connections outlive access.** Beyond B8 (removed members), a SignalR connection that is already open keeps receiving events after a password change, which ends every other session, and after an account is deleted directly in the database. The cookie is only checked when the connection starts. | `Realtime/InvestigationHub.cs:14-29` |
| R4 | P2 | 3 | **The API accepts repository URLs that the worker rejects.** The API marks any `http(s)` URL on host `github.com` as a GitHub repository, so `https://github.com/owner/repo/tree/main`, `https://github.com/owner` and `http://github.com/...` are all saved. The worker only accepts `https://github.com/<owner>/<repo>[.git]` and fails later, during discovery. `www.github.com` and SSH URLs (`git@github.com:o/r.git`) are refused or marked unsupported instead of normalised. Copying a URL from the browser while viewing a branch breaks the project, and with B3 it cannot be fixed. | `Projects/ProjectEndpoints.cs:88-95` vs `repos/github.py:25` |
| R5 | P3 | 3 | **Reopening an incident erases its resolution note** (`ResolutionNote = null`). The text survives only inside the `incident.resolved` event, which no page shows. | `Incidents/IncidentEndpoints.cs` (reopen branch) |
| R6 | P3 | 3 | Repositories over 50 MB (the archive download limit) cannot be read at all, with no partial fallback. Large monorepos fail discovery. | `repos/github.py:27`, `agents/test_runner.py:29` |
| R7 | P3 | 4 | **Double submits can end in a 500.** Adding the same member twice at once, saving the same integration for the first time twice, creating the same user twice and creating an alert token twice each hit a unique index without the `DbUpdateException` handling that other endpoints have. The user sees a server error instead of "already exists". From reading the code; not reproduced. | `Projects/MemberEndpoints.cs:48`, `Integrations/IntegrationEndpoints.cs:42-75`, `Auth/AccountEndpoints.cs` (create user), `Ingestion/AlertTokenEndpoints.cs` |
| R8 | P3 | 4 | A member cannot be promoted to owner, or an owner made a member, without removing and re-adding them, which briefly drops their access and is not audited (M24). | `Projects/MemberEndpoints.cs` |
| R9 | P2 | 5 | **On busy projects the logs that matter are cut first.** The investigation loads at most 20,000 records in its window, ordered oldest first, from every service. When there are more, the records near the end of the window (closest to the incident) and the affected service's records are the ones dropped, while info logs from noisy services fill the cap. The worker should filter by the affected service and level first, then keep the records closest to the start time. | `processor.py:207-229`, `agents/log_investigator.py:28` |
| R10 | P3 | 5 | The investigation window is fixed (2 hours before to 1 hour after the start, or the last 6 hours). The user cannot widen or narrow it for a slow-burning incident. | `agents/triage.py:25-27` |
| R11 | P3 | 5 | After any investigation finishes, the incident goes back to Open, even when someone changed it by hand meanwhile. Only Resolved is kept. | `processor.py:479` |
| R12 | P2 | 6 | **Credentials cannot be re-keyed.** Changing `HAUNTOPS_ENCRYPTION_KEY` makes every stored credential and webhook secret unreadable. There is no way to re-encrypt them with a new key, so a leaked key cannot be rotated without re-entering every credential. | `docs/operations.md:48`, `:137` |
| R13 | P3 | 6 | Jira must be Atlassian Cloud (`*.atlassian.net`); Jira Server and Data Center are refused. Slack must be an incoming webhook, so messages cannot be threaded or updated. | `Integrations/IntegrationEndpoints.cs` (Validate) |
| R14 | P3 | 6 | The page CSP allows inline scripts (`'unsafe-inline'`), a documented trade-off. A per-request nonce would close it at the cost of static rendering. | `apps/web/next.config.ts:14-25` |
| R15 | P2 | 6 | **I introduced a raw NUL character into `docs/security.md`** in an earlier, uncommitted step, which made GitHub treat the file as binary. **Fixed in this pass** (it now reads `\u0000`), and no other changed file contains one. | `docs/security.md` |
| R16 | P2 | 7 | **When a session ends, the user loses their place and any typed text.** On a 401 the app does a full reload to `/login` with no return address, and after signing in it always opens the overview. A long incident description being typed is lost. | `apps/web/src/lib/api.ts:25-29`, `app/login/page.tsx:30` |
| R17 | P3 | 7 | On small screens the header search box is hidden (`hidden md:block`) and the sidebar stacks above the content instead of folding into a menu. From reading the layout; not checked on a phone. | `components/app-shell.tsx` |
| R18 | P3 | 7 | Few live regions (10 in the whole app): saved and failed states of several forms are not announced to screen readers. A full accessibility audit (axe, keyboard-only run) has not been done. | `apps/web/src` |
| R19 | P2 | 8 | **One long log line rejects a whole JSON batch.** A message over 8,000 characters, such as a Java stack trace, fails validation, and the whole request of up to 1,000 records is refused. The OTLP endpoint truncates such messages instead. The JSON endpoint should do the same. | `Logs/LogIngestion.cs:63-64` vs `Logs/OtlpLogs.cs:85` |
| R20 | P3 | 8 | An OTLP batch with one record whose timestamp is out of range (both timestamps zero, or more than a day in the future) is refused as a whole. The Collector treats 400 as permanent and drops the batch. | `Logs/LogIngestion.cs:57`, `Logs/LogEndpoints.cs:83` |
| R21 | ~~P1~~ **Fixed 2026-12-06** | 9 | **The API and the sandbox ran on .NET 9, which went out of support on 10 November 2026** (Microsoft's support policy page, checked 2026-12-06). No more security fixes. .NET 10 is the current LTS release, supported until 14 November 2028. *Fixed:* everything now targets `net10.0` (SDK 10.0.404, EF Core 10.0.15, Npgsql 10.0.4), with .NET 10 images, CI and `dotnet-ef` 10.0.15. Checked with: 341 API, 235 worker and 11 sandbox tests passing, a demo investigation on a .NET 10 stack (the sandbox's tests fail on the suspect commit and pass on its parent, as designed), and the browser suite: 70 of 78 passed in the full run (1 skipped) and the 7 others passed when rerun one by one. They were timing failures, plus one test I first pointed at the wrong API address. | all `*.csproj` (`net9.0`), `services/api/Dockerfile:1,17`, `services/sandbox/Dockerfile:3` |
| R22 | ~~P1~~ **Fixed 2026-12-06** | 9 | **The sandbox could not build current .NET repositories.** It has only the .NET 9 SDK, which cannot build projects that target `net10.0`, the default for new .NET projects since November 2025. Their tests failed before they started. *Fixed:* the sandbox has the .NET 10 SDK, and its package cache also holds the .NET 8 and 9 reference and app-host packs, with `DOTNET_ROLL_FORWARD=Major`. The demo's tests ran offline in the image for `net10.0`, `net9.0` and `net8.0`. Packages a repository needs beyond the cache are still M34. | `services/sandbox/Dockerfile:3` |
| R23 | P2 | 9 | **No system status for administrators.** `/health` checks only the database. Nothing in the UI shows whether the worker and the sandbox are running, which model provider is active and whether its key works, whether the encryption key is set, or how many jobs are waiting. Settings shows only the profile. | `Program.cs:143-148`, `settings/page.tsx:295-309` |
| R24 | P3 | 9 | No product version anywhere (API, UI, image tags; the web package says 0.1.0) and no changelog, so an administrator cannot tell what they run or what an upgrade changes. Migrations run automatically on start with no backup step. | `Program.cs:186`, `docs/operations.md:93-101` |
| R25 | **P1** | 10 | **The demo never shows any AI output.** There are no recordings in `services/ai-worker/recordings` (0 files), and the default mode is replay, so triage, the only stage that uses a model, always reports "could not use a model" in the demo. The docs say so honestly, but the out-of-the-box experience has no model output at all. The spec task "Record real model runs for the demo incidents" is still open. | `services/ai-worker/recordings/`, `.kiro/specs/investigation-engine/tasks.md:10` |
| R26 | P2 | 10 | Open spec tasks: real-account checks for GitHub, Jira and Slack; the CI run on GitHub; the final checkpoints of auto-incidents (task 7) and list views (tasks 4, 4.11, 4.12, 5). The list-views conditions now hold (see `requirements.md`), but the boxes are unticked. | `.kiro/specs/*/tasks.md` |
| R27 | P3 | 10 | `docs/versions.md` is stale (Python 3.14 locally while the worker pins 3.12; the .NET note above). | `docs/versions.md` |

## Pass after 0.3.0 (security and edge cases)

A grey-box review of what 0.3.0 added (comments, assignees, verdicts and accuracy, auto-investigate, retrying actions, editing services, list filters, the postmortem page, reading GitHub without a token): the code of every new endpoint, a test per suspected gap written before the fix, and the docs against the code.

**Checked and holding:** every new endpoint checks project membership; strangers get 404 on comments, verdicts and services, members get 403 where owners are required; a service id from another project is not found through this project's URL; retrying claims the action in one update, so it cannot be sent twice; comments and verdicts are deleted with their incident or project; comments never reach the worker or the model; the postmortem and comments render text, not HTML.

| ID | P | Finding | Status |
|---|---|---|---|
| G1 | P2 | Removing a member left incidents assigned to them, shown as the assignee of a project they no longer belong to. | **Fixed.** They are unassigned in the same transaction, each incident's history says "Unassigned: the assignee left the project", and the audit entry counts them. Test: `MembershipEdgeTests`. |
| G2 | P2 | A disabled account could be made the assignee of an incident. | **Fixed.** Only active members can be assigned (400 otherwise). |
| G3 | P2 | Auto-investigate kept starting investigations in the name of an owner whose account was disabled. | **Fixed.** Nothing starts while that account is disabled. |
| G4 | P2 | When the owner who turned auto-investigate on left the project or was made a member, nothing ran any more, but the setting still showed it as on. | **Fixed.** It is switched off and audited; another owner can turn it on again. |
| G5 | P2 | The docs and the detection card said no investigation ever starts automatically, which is wrong when auto-investigate is on, and auto-investigate itself had no documentation. | **Fixed.** `docs/ingestion.md#auto-investigate`; the detection card says what happens for the project's setting. |
| G6 | P3 | Renaming a service broke the link to logs and alerts that still use the old name: alerts were no longer linked to it, detection stopped linking bursts, and investigations no longer put its logs first. | **Fixed.** A service keeps its previous names (up to 20); alerts, log detection and investigations match them, a current name always wins over another service's old name, and the services list shows them. Tests: `MembershipEdgeTests`, `AlertReceiverTests`, worker `test_detection_renamed_service.py`. |
| G7 | P3 | `GET /api/v1/insights/accuracy?projectId=` with a project the caller cannot see returned zeros, where search returns 404. | **Fixed.** 404, as in search. |

## Improvements

1. **Repository step in the wizard:** test the token right after it is entered, show the result inline and let the user fix it before the project is created. This fixes B1–B3 together.
2. **"Fix it" links:** every limitation that has a cause the user can fix (no model, no token, token rejected, no logs) gets a button that opens the right page, on the right project.
3. **Setup checklist on the project page:** repository, token, discovery, log token, alert receiver, detection, model. Each shows done or not, with a link.
4. **First-run model step:** after the administrator account is created, offer to configure a model (or keep replay mode).
5. **Readable errors in the wizard:** show the API's field errors next to their fields instead of only the first one at the bottom.

## Suggested order

0. ~~R21 and R22: move to .NET 10~~ (done). R25: record model runs for the demo incidents, which needs a model key.
1. B1–B3 together with M3 and R4 (edit project, normalise repository URLs): the setup flow you reported.
2. M1, M2, B5, B6: model provider in the UI, including a native Anthropic adapter and keyless local models.
3. M7, M9: user and member management.
4. B9 (gzip from the Collector) and B11 (error pages): small and visible.
5. M24 (audit membership, incidents and users) and B12 (sign out everywhere).
6. B4, B7, B10, B14, M18: small fixes, about an hour each.
7. M13, M12, M14, M15: incident lifecycle.
8. M34 (sandbox dependencies): the biggest one for real repositories, needs its own design.
9. The rest as time allows.
