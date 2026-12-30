# Structured log ingestion

HauntOps investigates logs that you send to it. Any system that can make an HTTP request can send structured logs. Logs kept in Grafana Loki, Elastic or Azure Monitor can instead be read at investigation time ([observability.md](observability.md)).

Schema: [`contracts/log-ingest-request.schema.json`](../contracts/log-ingest-request.schema.json)

## Endpoint

```
POST /api/v1/projects/{projectId}/logs
Content-Type: application/json
```

```json
{
  "source": "app.jsonl",
  "records": [
    {
      "recordId": "orders-000123",
      "timestamp": "2026-01-15T10:00:12.345Z",
      "level": "error",
      "service": "order-service",
      "message": "POST /api/orders 500 36ms",
      "requestId": "req-00361",
      "traceId": "4bf92f3577b34da6",
      "attributes": { "http.status_code": 500 }
    }
  ]
}
```

| Field | Required | Rules |
|---|---|---|
| `source` | yes | 1-100 characters: letters, digits and `. _ : / -` |
| `records` | yes | 1-1000 records per request. Bodies over 2 MB are rejected |
| `timestamp` | yes | ISO 8601 with an offset. Within the last 10 years and not in the future |
| `level` | yes | `trace`, `debug`, `info`, `warn`, `error` or `fatal` |
| `service` | yes | 1-200 characters |
| `message` | yes | At least 1 character. Longer than 8000 characters (a stack trace, say) is cut to 8000 when stored; the rest of the batch is unaffected. |
| `recordId` | no | Up to 200 characters. A record whose id is already stored for the same project and source is skipped, so a batch can be retried safely |
| `requestId`, `traceId` | no | Up to 200 characters. Used to follow one request across services |
| `attributes` | no | JSON object, at most 50 properties and 8000 characters |

Tip for .NET services: stack traces with line numbers let HauntOps compare errors more exactly. See [how to get them in production](hypotheses.md#line-numbers-in-net-stack-traces).

Response: `200 {"accepted": 10, "duplicates": 2}`. Invalid batches return `400` with problem details naming each failing field (for example `records[3].message`), and nothing from the batch is stored.

## Access

- The caller sends the project's ingestion token, or is signed in and a member of the project ([ingestion.md](ingestion.md)).
- The endpoint is rate limited per project and client address (60 requests per minute by default, `RateLimit__IngestPerMinute`).
- Logs sent to a demo project are stored as demo data.

## Search stored records

**Logs** on a project page searches the records the project has stored, newest first. An incident's summary links to the logs from half an hour before its start to an hour after, for its service.

```
GET /api/v1/projects/{projectId}/logs?q=timeout&service=order-service&level=warn&from=...&to=...&take=100&cursor=...
```

| Parameter | Rules |
|---|---|
| `q` | Up to 200 characters. Part of the message in any case, or an exact request or trace id |
| `service` | Exact name. Includes records stored under names the service had before a rename |
| `level` | This level and above |
| `from`, `to` | ISO 8601. At most 31 days apart. Default: the last 24 hours |
| `take` | 1-200 records, default 100 |
| `cursor` | `nextCursor` of the previous page. Send the same `from` and `to` with it |

- **Only stored records.** Loki, Elastic and Azure Monitor are not asked. Records an investigation read from them are stored, so those are found.
- **Redacted.** Records are stored as received, and secret-like values are redacted on every read. Text that redaction hides cannot be searched for, so a search does not confirm a guessed secret. Attributes are not searched or shown.
- **Bounded.** A search is stopped after 10 seconds (`Logs__SearchTimeoutSeconds`) with advice to narrow it. The limit is 60 searches per minute per user (`RateLimit__LogSearchPerMinute`).
- Members of the project only. Other projects return `404`.

## How the log investigator uses the records

The log investigator reads only the project's records inside the triage time window (at most 20,000). It does not call a model. It:

1. Groups `error` and `fatal` records by service and normalised message. Ids, numbers and quoted values are replaced, so `timeout after 5000ms` and `timeout after 37ms` are one pattern.
2. Compares the error count per 5-minute interval with the earlier part of the window.
3. Follows request ids across services for the largest groups.
4. Flags records that mention a deployment or release. This is a keyword match and is reported as one.

Each group, request chain and keyword match becomes an evidence row with the original record ids, a redacted excerpt, and a reliability weight with notes (0.9 for structured records, 0.8 for request-id correlation, 0.7 for repeated warnings, 0.5 for keyword matches). The weights feed the [investigative score](hypotheses.md#investigative-score). They are not probabilities.

Records are stored as received. Secret-like values are redacted when evidence and prompts are built from them, not at ingestion.

## Detecting incidents from stored logs

When an owner turns detection on, HauntOps opens an incident for a burst of matching records from one service with the same message pattern (the pattern described above) in a fixed time window. It calls no model and starts no investigation. See [detection.md](detection.md).

## Authentication

Signed-in project members can send logs with their session. Collectors use a project token (`Authorization: Bearer hops_...`); OpenTelemetry exporters can use the OTLP endpoint. See [ingestion.md](ingestion.md).
