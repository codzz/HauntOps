# Design: native alert receivers

## Authentication
A new `alert_tokens` table with one row per project: `project_id` (key, cascade), `token_hash`, `hint`, `created_by`, `created_at`, `last_used_at`. The value starts with `hopa_`, so it can never match the `hops_` log token check. Lookup is by project id and hash.

Both senders can send `Authorization: Bearer <token>`. TLS is required when the sender is on another host, as for log tokens. There is no replay window; deduplication makes a replayed notification harmless.

## Owner endpoints
`GET`, `POST` (create or replace) and `DELETE /api/v1/projects/{id}/alert-token`, following the webhook secret endpoints.

## Parsing
One parser serves both senders: Grafana's payload is a superset of the Alertmanager `alerts` array (`status`, `labels`, `annotations`, `startsAt`, `fingerprint`, `generatorURL`).

- Title: `annotations.summary`, else `labels.alertname`, else "Alert without a name".
- Description: `annotations.description`, then labels, annotations and the generator URL.
- `occurredAt`: `startsAt` when it is within the last 10 years and not more than a day ahead, else null.
- Idempotency key: `<sender>:<sha256(fingerprint|startsAt)>`. Without a fingerprint, the sorted labels are used instead.

## Response
`200 {"created": n, "duplicates": n, "ignored": n, "incidentIds": [...]}`. Each incident is saved on its own, so a unique violation from a concurrent delivery counts as a duplicate without losing the rest.

## Non-goals
PagerDuty and Opsgenie, closing incidents on resolved notices, auto-investigation.
