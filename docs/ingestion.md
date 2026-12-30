# Sending logs and alerts to HauntOps

Project owners manage these credentials on the project page, under "Sending data to this project". Each is shown once, when created.

## Project tokens (logs)

A token lets a collector write logs to one project and do nothing else. HauntOps stores only its SHA-256 hash.

```bash
curl -X POST "http://127.0.0.1:8080/api/v1/projects/$PROJECT_ID/logs" \
  -H "Authorization: Bearer $HAUNTOPS_TOKEN" -H "Content-Type: application/json" \
  -d '{"source":"app.jsonl","records":[{"timestamp":"2026-03-01T10:00:00Z","level":"error","service":"billing","message":"boom"}]}'
```

The body format is in [log-ingestion.md](log-ingestion.md). Signed-in project members can call the same endpoint with their session. A revoked token, or a token of another project, gets 401.

### OpenTelemetry (OTLP/HTTP, JSON)

`POST /api/v1/projects/{id}/otlp/v1/logs` accepts an OTLP `ExportLogsServiceRequest` in the JSON encoding. For the OpenTelemetry Collector:

```yaml
exporters:
  otlp_http/hauntops:          # "otlphttp" in older Collector versions
    logs_endpoint: http://hauntops-api:8080/api/v1/projects/<project-id>/otlp/v1/logs
    encoding: json
    headers:
      Authorization: "Bearer ${env:HAUNTOPS_TOKEN}"
```

The Collector compresses requests with gzip by default; HauntOps accepts gzip, deflate and Brotli request bodies on every endpoint. The size limit applies to the decompressed body, so a small compressed body that expands past it gets 413.

| OTLP field | Stored as |
|---|---|
| resource attribute `service.name` | service (`unknown_service` when missing) |
| `severityNumber` (1-4 trace, 5-8 debug, 9-12 info, 13-16 warn, 17-20 error, 21-24 fatal), else `severityText` | level (info when neither is set) |
| `body` | message (structured bodies as JSON) |
| `timeUnixNano`, else `observedTimeUnixNano` | timestamp |
| `traceId`; attribute `http.request_id`, `request.id` or `request_id` | trace id; request id |
| other attributes, `spanId`, resource attributes (prefixed `resource.`) | attributes (within the 50-field, 8,000-character limit) |

Each record gets an id derived from its content, so an exporter that retries a batch does not store it twice. The protobuf encoding is not supported (415); set the exporter's encoding to JSON. Bodies up to 8 MB (decompressed) are accepted and stored in batches of 1,000 records. A record whose timestamp is more than a day in the future or more than 10 years old is not stored, and the response reports it as an OTLP partial success (`partialSuccess.rejectedLogRecords`) instead of refusing the whole export, which the Collector would drop.

## Alertmanager and Grafana

These receivers accept the senders' own webhook payloads, so no relay script is needed. Create an alert token on the project page. It is shown once, only its hash is stored, and it can only deliver alerts.

```yaml
# alertmanager.yml
receivers:
  - name: hauntops
    webhook_configs:
      - url: http://hauntops-api:8080/api/v1/webhooks/alerts/<project-id>/alertmanager
        send_resolved: true
        http_config:
          authorization:
            type: Bearer
            credentials_file: /etc/alertmanager/hauntops-token
```

In Grafana, add a **Webhook** contact point with the URL `.../api/v1/webhooks/alerts/<project-id>/grafana`, set the authorization header scheme to `Bearer` and paste the token as its credentials.

- **Incidents:** each firing alert opens one incident, with source `webhook:alertmanager` or `webhook:grafana`. Resolved alerts open nothing. They resolve the incident that the same alert opened.
- **Repeats:** the same alert with the same start time opens no second incident. The same alert firing again later does.
- **Title:** the `summary` annotation, else the `alertname` label.
- **Severity:** from the `severity` label. `critical`, `page`, `p1` are Critical; `error`, `high`, `p2` are High; `info`, `low`, `none`, `p4` are Low; anything else is Medium.
- **Service:** the `service` label, else `job`, linked only when it exactly matches a registered service's name or one of its previous names (kept when a service is renamed).
- **Text:** secret-like values are redacted before the incident is stored.
- **Response:** `200` with `created`, `duplicates`, `resolved`, `ignored` and `incidentIds`. A wrong or missing token and an unknown project all get 401.
- **Limits:** 256 KB and 100 alerts per request; the same rate limit as the alert webhook.
- **Network:** the token is a bearer credential, so use TLS when the sender is on another host.

## Alert webhook

Enabling the webhook creates a signing secret. Each signed request to `POST /api/v1/webhooks/alerts/{projectId}` creates one incident (body: `contracts/alert-webhook.schema.json`).

Sign every request:

1. `timestamp` = current Unix time in seconds, sent as `X-HauntOps-Timestamp`.
2. `signature` = hex HMAC-SHA256 of `<timestamp>.<raw body>` with the signing secret, sent as `X-HauntOps-Signature: sha256=<signature>`.

```bash
BODY='{"title":"Error rate above 5%","severity":"High","service":"billing","source":"alertmanager","idempotencyKey":"alert-123"}'
TS=$(date +%s)
SIG=$(printf '%s.%s' "$TS" "$BODY" | openssl dgst -sha256 -hmac "$HAUNTOPS_WEBHOOK_SECRET" -hex | sed 's/^.* //')
curl -X POST "http://127.0.0.1:8080/api/v1/webhooks/alerts/$PROJECT_ID" -H "Content-Type: application/json" \
  -H "X-HauntOps-Timestamp: $TS" -H "X-HauntOps-Signature: sha256=$SIG" -d "$BODY"
```

- **Replays:** timestamps more than five minutes from the server clock are rejected. A repeated `idempotencyKey` (or `X-HauntOps-Delivery` header) returns the existing incident with `"duplicate": true` instead of creating another.
- **Errors:** a missing or wrong signature, a stale timestamp and an unknown project all get the same 401, so the endpoint does not reveal which projects exist. A correctly signed but invalid body gets 400 with the failing fields.
- **Services:** `service` is matched against the project's registered services, by name or by a previous name of a renamed service. Unknown names are written into the description, not added as services. `labels` are appended to the description.
- **Limits:** 256 KB per request; 30 requests per minute per project and client address (`RateLimit__WebhookPerMinute`).
- **Rotation:** rotating the secret invalidates the old one immediately. The secret is stored encrypted with `HAUNTOPS_ENCRYPTION_KEY`, because verifying a signature needs it.

Webhook incidents are not investigated automatically unless a project owner turns on **Investigate new incidents automatically** in the project settings (see [Auto-investigate](#auto-investigate)); otherwise investigating stays a human decision.

HauntOps can also open incidents from the log records a project already stores, without a webhook. See [detection.md](detection.md).

## Auto-investigate

By default a person starts every investigation. A project owner can turn on **Investigate new incidents automatically** in the project settings. Then every incident opened in that project after the switch was turned on, from any source (a person, the alert webhook, Alertmanager, Grafana or log detection), starts one investigation within about 15 seconds.

- **Off by default.** In `live` model mode each investigation sends the incident's text (secrets redacted) to the model provider, and each one runs the repository's tests twice.
- **Requester.** The investigation is recorded as requested by the owner who turned the switch on, and its audit entry says `automatic: true`.
- **Limited.** A project runs at most 3 automatic investigations at once, queued or running. An owner can set the limit from 1 to 20 in the project settings. An incident that arrives while the limit is reached is still created, but it waits for a person: the incident page and its history say why, and the audit trail records it as `investigation.auto_skipped`. It is not picked up later when a place becomes free, so a burst of alerts cannot build a long queue. Investigations that people start are never limited and use no places.
- **Only new, open incidents.** Incidents that existed before the switch was turned on, resolved incidents and incidents that already have an investigation are left alone. An investigation that fails is not retried automatically.
- **Pauses with its owner.** It only runs while that owner is still an owner of the project and their account is enabled. If they leave the project or are made a member, auto-investigate is switched off and the change is audited; another owner can turn it on again. While their account is disabled, nothing starts.
