# Phase 8: Operations (metrics, notifications, live-update retries, HTTPS, backups) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** An operator can scrape HauntOps with Prometheus, people hear about finished investigations, waiting approvals and failed jobs without watching the page, live updates that failed are retried instead of lost, and HTTPS and backups are a tested part of the install rather than a guide.

**Architecture:** The API exposes `/metrics` (Prometheus text format, hand-written, no new package) built from the database at scrape time, so it covers the API, the worker queue and the sandbox runs alike; it answers only with `HAUNTOPS_METRICS_TOKEN`. A notification dispatcher in the API reads `incident_events` after a stored cursor (and dead-lettered jobs) and writes per-user in-app notifications, then sends email (when SMTP is configured and the user opted in) and Slack messages (through the project's existing Slack integration when its owner opted in). The web app shows a bell with unread notifications and raises browser notifications while it is open. The outbox publisher retries with backoff instead of giving up after ten tries, and administrators can retry undeliverable updates. A compose profile adds Caddy for HTTPS; `scripts/backup.sh` and `scripts/restore.sh` are exercised by a check script in CI's compose job.

**Tech Stack:** ASP.NET Core 10 background services, EF Core 10 / PostgreSQL, MailKit (existing `IEmailSender`), Next.js (Notification API), Caddy 2 (image), Bash, PowerShell. No new NuGet or npm packages.

**Spec:** `docs/superpowers/plans/2026-12-06-roadmap.md` (Phase 8: "metrics endpoints are off unless a token is set; notification channels reuse the integrations' encryption") and `docs/verification/gaps.md` M22, M43, M45, M48, R2.

## Global Constraints

- `/metrics` answers 404 when `HAUNTOPS_METRICS_TOKEN` is unset, 401 without `Authorization: Bearer <token>` (constant-time compare), and never includes names, titles, emails or ids — only counts by status, kind or project count buckets.
- Notifications carry an incident title, project name, status and a link (`HAUNTOPS_PUBLIC_URL` + path, or a relative path in-app). They never include log text, evidence, model output or credentials.
- Email notifications only when SMTP is configured and the user turned them on (default off). Slack only through a project's stored Slack integration (encrypted, as today) and only when a project owner turned it on (default off). In-app notifications are always on.
- Delivery failures never block the dispatcher: they are logged and recorded on the notification (`email_error`, `slack_error`), and the cursor advances.
- One dispatcher at a time across API instances (row lock on the cursor row).
- Outbox: attempts back off `min(2^attempts, 600)` seconds via `next_attempt_at`; after 20 attempts a message is undeliverable, counted on System status and in metrics, and `POST /api/v1/admin/live-updates/retry` (admins, audited) makes them eligible again.
- HTTPS profile: `docker compose --profile https up -d` with `HAUNTOPS_DOMAIN` (default `localhost`, which uses Caddy's internal CA); ports `HTTPS_PORT` (default 443) and `HTTP_PORT` (default 80); sets `HAUNTOPS_SECURE_COOKIES=true` through the documented env.
- Backups: `scripts/backup.sh [dir]` writes `hauntops-YYYYMMDD-HHMMSS.sql.gz` with `pg_dump` inside the postgres container, keeps the newest `BACKUP_KEEP` (default 14); `scripts/restore.sh <file>` restores into the running stack after stopping api and worker. Both refuse to run without the compose project's postgres container.

## Review Focus

1. A metrics scrape with a wrong token, a missing token or a token of a different length must be refused, and the endpoint must not exist without the setting.
2. A user removed from a project must not receive notifications for its later events; a disabled user receives none.
3. Two API instances must not send the same email or Slack message twice for one event.
4. An SMTP or Slack outage must not stall in-app notifications or the cursor.
5. The backup must restore into a working stack (row counts match, the API answers) — checked, not assumed.

---

### Task 1: Prometheus metrics (API)

**Files:** new `Admin/MetricsEndpoint.cs`; `Program.cs`; test `MetricsTests.cs`.
- Metrics (all gauges read at scrape time): `hauntops_jobs{status}`, `hauntops_jobs_dead_lettered`, `hauntops_investigations{status}`, `hauntops_incidents_open`, `hauntops_discovery_runs{status}`, `hauntops_outbox_pending`, `hauntops_outbox_undeliverable`, `hauntops_workers_alive` (heartbeat within 2 minutes), `hauntops_worker_heartbeat_age_seconds` (oldest live worker), `hauntops_model_calls_24h`, `hauntops_model_cost_24h`, `hauntops_build_info{version}` = 1.
- [ ] Tests: 404 without the setting; 401 without or with a wrong token; 200 `text/plain; version=0.0.4` with `# TYPE` lines and values matching seeded rows; no incident title or email in the body. Fail, implement, pass. Commit `feat: Prometheus metrics endpoint`.

### Task 2: Retrying undelivered live updates (API)

**Files:** `Entities.cs` (`OutboxMessage.NextAttemptAt`), DbContext, migration `OutboxRetry`, schema; `Realtime/OutboxPublisher.cs`; `Admin/StatusEndpoints.cs` (constant 20, retry endpoint); web `system-status-card.tsx` (Retry button); test `OutboxRetryTests.cs`.
- [ ] Tests: a failing broadcast sets `next_attempt_at` in the future and the row is skipped until then; after 20 failures it is undeliverable and counted on System status; the retry endpoint resets attempts for admins only and is audited; a later successful broadcast publishes it. Fail, implement, pass. Commit `feat: live updates are retried with backoff and can be retried by administrators`.

### Task 3: Notifications (API)

**Files:** `Entities.cs` (`Notification`: id, user_id FK cascade, project_id, incident_id?, kind, title, body, link, created_at, read_at, email_sent_at, email_error, slack_error; `NotificationPreference` on `User`: `EmailNotifications` bool; `ProjectNotificationSettings`: project_id PK, slack_enabled, updated_by, updated_at; `NotificationCursor` singleton: last_sequence, last_job_check), DbContext, migration `Notifications`, schema; new `Notifications/NotificationDispatcher.cs` (BackgroundService), `Notifications/NotificationEndpoints.cs`; `Approvals/ApprovalEndpoints.cs` (notify owners on propose); test `NotificationTests.cs`.
- Kinds and recipients: `investigation.completed` / `investigation.failed` → the member who requested it (payload `requestedBy`) plus the incident's assignee; `approval.waiting` → the project's owners except the proposer; `job.dead_lettered` → administrators.
- Endpoints: `GET /api/v1/notifications?unread=` (own, newest first, 50), `POST /api/v1/notifications/read {ids|all}`, `GET/PUT /api/v1/account/notifications {email}`, `GET/PUT /api/v1/projects/{id}/notifications {slack}` (owners; 409 when the project has no Slack integration).
- [ ] Tests: a completed investigation notifies its requester and assignee once, even when the dispatcher runs twice or concurrently; a member removed before the event gets nothing; email goes out only with the preference on and SMTP configured (RecordingEmailSender), and an SMTP failure is recorded without stopping later notifications; Slack posts once to the project's webhook (FakeHttpHandler) only when enabled, without log text; an approval notifies the other owners; a dead-lettered job notifies administrators once; read marking only touches own rows. Fail, implement, pass. Commit `feat: notifications in the app, by email and to Slack`.

### Task 4: Web (bell, browser notifications, preferences)

**Files:** new `notification-bell.tsx` (app shell header: unread count, list, mark read, link; polls every 30 s and asks once for browser-notification permission from a button, then shows a `Notification` for new items while the app is open); `email-card.tsx` or new `notification-settings-card.tsx` (email toggle); project page owners' card (Slack toggle); `system-status-card.tsx` retry; `types.ts`; `e2e/notifications.spec.ts`.
- [ ] Browser tests (real stack): finishing an investigation shows a notification in the bell with a link to the incident and marking it read clears the count; the email preference saves; an administrator retries undeliverable updates from System status (count faked through the API route). Commit `feat: notification bell, browser notifications and preferences`.

### Task 5: HTTPS profile and tested backups

**Files:** `docker-compose.yml` (`caddy` service under profile `https`), `deploy/Caddyfile`, `.env.example` (HAUNTOPS_DOMAIN, HTTPS_PORT, HTTP_PORT, BACKUP_KEEP, HAUNTOPS_METRICS_TOKEN), `scripts/backup.sh`, `scripts/restore.sh`, new `scripts/ops-check.ps1` (starts a throwaway stack with the https profile, checks `https://localhost:<port>/api/v1/health` with the internal CA, creates data, backs up, wipes the volume, restores, compares row counts, checks the API answers), CI compose job runs the backup part; docs `docs/operations.md` (HTTPS, backups, metrics, notifications), `CHANGELOG.md`, `README.md`, `gaps.md`.
- [ ] Run `scripts/ops-check.ps1` locally and in CI; commit `feat: HTTPS compose profile and tested backup and restore scripts` and `docs: operations`.

## Not in this phase (recorded in gaps.md)

- Web push when the app is closed (needs a push service and VAPID keys), Microsoft Teams, PagerDuty and other channels.
- Worker-side `/metrics` (the API reports the worker's queue and heartbeats from the database).
- Off-site backup upload and point-in-time recovery.
