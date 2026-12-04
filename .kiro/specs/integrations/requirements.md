# Integration adapters: requirements

## Introduction
Optional connections to GitHub, Jira and Slack, and machine ingestion of logs and alerts. HauntOps stays useful without any of them. Covers Tasks 17, 18 and 19.

## Requirements

### R1 Credentials
- Only project owners SHALL save, test or remove integration credentials.
- Credentials SHALL be encrypted at rest and SHALL never be returned by the API or shown again; the UI SHALL show only the last four characters.
- WHEN the encryption key is not configured THEN saving a credential SHALL fail with a clear message.

### R2 Connection tests
- A connection test SHALL make one read-only request and record the result.
- WHEN an integration has no read-only check (Slack incoming webhooks) THEN the test SHALL say it was not tested instead of sending a message.
- The server SHALL only call known provider hosts: `api.github.com`, `*.atlassian.net` sites and `hooks.slack.com`. Outbound calls SHALL not follow redirects.

### R3 Log ingestion
- Collectors SHALL send logs with a project token, as structured JSON or OTLP/HTTP JSON.
- Tokens SHALL be shown once and stored as hashes. A token SHALL only write logs to its own project.
- Retried OTLP batches SHALL NOT be stored twice.

### R4 Alert webhook
- Monitoring systems SHALL create incidents through a webhook signed with HMAC-SHA256 over the timestamp and body.
- Requests with a missing, wrong or stale signature (more than five minutes off) SHALL be refused with the same answer.
- An idempotency key SHALL make repeated deliveries return the first incident.
