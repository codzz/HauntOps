# Logs and metrics from your own systems

Investigations can read the incident's time window straight from the systems a project already uses, so logs do not have to be sent to HauntOps first:

- **Grafana Loki**, **Elastic** and **Azure Monitor** for logs.
- **Prometheus** for metrics.

Each one is optional and set per project. A project owner configures it on the **Integrations** page, under *Logs and metrics*. Saving runs a connection test straight away. HauntOps only reads from these systems.

## What happens during an investigation

1. **Logs.** Before the log investigator runs, the worker reads the window's records from every connected log source and stores them with the project's other log records, marked as pulled. Pushed and pulled records are then analysed together: error groups, the rate change, request chains and deployment mentions ([log-ingestion.md](log-ingestion.md)). Evidence built from pulled records says which system they came from.
2. **Metrics.** A metrics investigator runs each Prometheus query over the window and compares the values before and after the incident started. It reports a series as having *risen* when the highest value after the start is at least twice the median before it. A series that started at zero also counts as risen once it goes above zero. Each query that returned data becomes one *Metric* evidence item, whether it changed or not: a flat error rate is evidence too. A rise appears on the report's timeline. It is a time correlation, never presented as the cause.

Which services are asked for: the incident's service and its earlier names, or every service of the project when the incident names none. Wherever a query contains `{services}`, HauntOps puts those names there. Each name is escaped for the query language, so a name cannot change the query around it.

Limits:

- At most 5,000 log records per source per investigation, the oldest first. If there were more, the investigation says so.
- At most 10 Prometheus queries per project.
- At most 10 series per query: the ones with the largest rise.
- About 240 points per series.

If a source cannot be read (wrong address, refused credential, a sign-in page instead of the API), the investigation records that as a limitation and goes on. Nothing is guessed in its place.

Pulled records are never used by log detection, so reading a source can never open new incidents. They follow the same retention as pushed logs.

## Server addresses

Prometheus, Loki and Elastic addresses must use HTTPS. Addresses on private, loopback or link-local networks are refused unless the installation sets `HAUNTOPS_ALLOW_PRIVATE_HOSTS=true`. This is common for monitoring that runs inside your network. The address is checked when it is saved, at every connection test, and again on every connection the worker makes. Redirects are not followed.

## Authentication

Prometheus, Loki and Elastic offer the same choices:

| Choice | What is sent |
|---|---|
| None | Nothing. No credential is stored, and a stored one is deleted when you switch to None. |
| Bearer token | `Authorization: Bearer <token>` |
| Basic | `Authorization: Basic …`. Enter the credential as `user:password`; for Grafana Cloud that is the instance id and an access token. |
| API key (Elastic only) | `Authorization: ApiKey <encoded key>`: the encoded value Elastic shows when it creates the key. |

Credentials are encrypted like every other integration credential, and only their last four characters are shown ([integrations.md](integrations.md#how-credentials-are-stored)).

## Grafana Loki

| Setting | Default | Notes |
|---|---|---|
| Server address | (required) | For example `https://loki.example.com`, or your Grafana Cloud Loki URL. |
| LogQL query | `{service_name=~"{services}"}` | A log stream selector, optionally with filters. |
| Service label | `service_name` | Falls back to `service`, `app`, `job` or `container`. |
| Level label | `level` | For JSON lines, `level`, `severity` or `lvl` in the line is used when the label is missing. |

The connection test calls `GET /loki/api/v1/labels`; investigations call `GET /loki/api/v1/query_range`. In JSON log lines, `msg` or `message` becomes the message, and `request_id` or `trace_id` becomes the request id.

## Elastic

| Setting | Default |
|---|---|
| Server address | (required), for example `https://elastic.example.com:9200` |
| Index pattern | `logs-*` |
| Timestamp, message, level, service and request id fields | `@timestamp`, `message`, `log.level`, `service.name`, `trace.id` (Elastic Common Schema) |

The connection test calls `GET /{index}/_count`; investigations call `POST /{index}/_search` with a time range, the service names as a `terms` filter, and a sort on the timestamp. Fields can be nested (`{"log": {"level": …}}`) or flat (`{"log.level": …}`). A key that can read the indices is enough.

## Azure Monitor

HauntOps signs in as an app registration and queries a Log Analytics workspace.

1. In Microsoft Entra ID, create an app registration and a client secret.
2. On the Log Analytics workspace, give the app the **Log Analytics Reader** role.
3. Enter the tenant id, the app's client id, the workspace id and the client secret.

The query is KQL and must return the columns `timestamp`, `level`, `service` and `message` (`requestId` is optional). HauntOps adds the time range and a row limit. Leave the query empty for the default, which reads Application Insights traces:

```kusto
AppTraces
| where array_length(dynamic([{services}])) == 0 or AppRoleName in (dynamic([{services}]))
| project timestamp = TimeGenerated, level = case(SeverityLevel >= 4, "fatal", SeverityLevel == 3, "error", SeverityLevel == 2, "warn", "info"), service = AppRoleName, message = Message, requestId = OperationId
```

The connection test signs in at `login.microsoftonline.com` and runs `print 1` on the workspace through `api.loganalytics.io`.

## Prometheus

| Setting | Notes |
|---|---|
| Server address | For example `https://prometheus.example.com`. Any server with the Prometheus HTTP API works: Thanos, Mimir, VictoriaMetrics and Grafana Cloud. |
| Queries | 1 to 10, each with a name and a PromQL expression. |

Examples (adjust the metric names to yours):

```promql
sum(rate(http_requests_total{service=~"{services}",code=~"5.."}[5m]))
histogram_quantile(0.95, sum by (le) (rate(http_request_duration_seconds_bucket{service=~"{services}"}[5m])))
```

The connection test calls `GET /api/v1/status/buildinfo`. Investigations call `GET /api/v1/query_range` with a step of the window divided by 240, and at least 15 seconds. Values that are `NaN` or infinite are left out and noted. A query that returns a single value instead of a range is noted and not analysed.

## Known limits

- The analyst does not yet score metric evidence for or against a hypothesis. Metric evidence appears in the evidence list, the report and its timeline.
- CloudWatch Logs and Datadog are not supported.
- **Not checked against real accounts.** Each adapter is tested against a fake server that answers like the real API: Loki `query_range`, Elastic `_search`, the Microsoft sign-in and Log Analytics query endpoints, and Prometheus `query_range`. None has been run against a real Loki, Elastic, Azure Monitor or Prometheus yet.
