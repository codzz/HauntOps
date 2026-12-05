# Sending logs and alerts to HauntOps

Project owners manage these credentials on the project page, under "Sending data to this project". Both are shown once, when created.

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
  otlphttp/hauntops:
    logs_endpoint: http://hauntops-api:8080/api/v1/projects/<project-id>/otlp/v1/logs
    encoding: json
    headers:
      Authorization: "Bearer ${env:HAUNTOPS_TOKEN}"
```

| OTLP field | Stored as |
|---|---|
| resource attribute `service.name` | service (`unknown_service` when missing) |
| `severityNumber` (1-4 trace, 5-8 debug, 9-12 info, 13-16 warn, 17-20 error, 21-24 fatal), else `severityText` | level (info when neither is set) |
| `body` | message (structured bodies as JSON) |
| `timeUnixNano`, else `observedTimeUnixNano` | timestamp |
| `traceId`; attribute `http.request_id`, `request.id` or `request_id` | trace id; request id |
| other attributes, `spanId`, resource attributes (prefixed `resource.`) | attributes (within the 50-field, 8,000-character limit) |

Each record gets an id derived from its content, so an exporter that retries a batch does not store it twice. The protobuf encoding is not supported (415); set the exporter's encoding to JSON. Bodies up to 8 MB are accepted and stored in batches of 1,000 records.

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
- **Services:** `service` is matched against the project's registered services. Unknown names are written into the description, not added as services. `labels` are appended to the description.
- **Limits:** 256 KB per request; 30 requests per minute per project and client address (`RateLimit__WebhookPerMinute`).
- **Rotation:** rotating the secret invalidates the old one immediately. The secret is stored encrypted with `HAUNTOPS_ENCRYPTION_KEY`, because verifying a signature needs it.

Webhook incidents are not investigated automatically; investigating stays a human decision.

HauntOps can also open incidents from the log records a project already stores, without a webhook. See [detection.md](detection.md).
