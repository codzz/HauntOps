# Incident report: Order pages fail more and more often (BENCHMARK DATA)

> **DEMO DATA.** This report is built from demo fixtures, not live evidence.

- Severity: Critical
- Start: 2026-12-11T14:00:00+00:00
- Generated: 2026-12-28T17:12:46.179880Z by HauntOps from stored records. No model wrote this report.

## Summary

Leading hypothesis: outside the repository, challenged, investigative score 0.80. The errors originate outside this repository: the database was unavailable or did not answer. The log says: "Unhandled exception while handling GET /orders/{id}: Npgsql.PostgresException (0x80004005): 53300: remaining connection slots are reserved for roles with the SUPERUSER attribute".

The investigative score orders hypotheses by the reliability of supporting minus contradicting evidence. It is not a probability.

## What is known

- 170 records from reporting: "Unhandled exception while handling GET /orders/{id}: Npgsql.PostgresException (<n>x8<n>): <n>: remaining connection slo…" (E1)
- 170 records from reporting: "GET /orders/{id} <n> <n>ms" (E2)

## What remains unknown

- No affected service was specified on the incident.
- No log record mentions a deployment or release in the window; the deployment investigator reads CI/CD records.
- Metrics (error rate, latency, saturation) for the affected services.
- Deployment records (CI/CD) for the day before the incident.
- Deployment records are not connected, so it is unknown which of these commits were running at the incident.
- A test result that reproduces the failure.

## Timeline

- 2026-12-11T12:30:00Z: Commit 1a360157a7: Stream large reports (E3)
- 2026-12-11T13:10:00Z: Commit bfcd72e048: Explain the order lookup (E5)
- 2026-12-11T14:00:00Z: Incident start (as reported)
- 2026-12-11T14:05:07Z: First error of group: 170 records from reporting: "Unhandled exception while handling GET /orders/{id}: Npgsql.PostgresException (<n>x8<n>): <n>: remaining connection slo…" (E1)
- 2026-12-11T14:05:07Z: First error of group: 170 records from reporting: "GET /orders/{id} <n> <n>ms" (E2)

## Hypotheses

1. **Outside the repository** (Challenged, score 0.80): The errors originate outside this repository: the database was unavailable or did not answer. The log says: "Unhandled exception while handling GET /orders/{id}: Npgsql.PostgresException (0x80004005): 53300: remaining connection slots are reserved for roles with the SUPERUSER attribute".
   - Supporting: E1, E2. Contradicting: E6, E7.
   - Supporting: 0.90 (Log) + 0.90 (Log). Contradicting: 0.25 (Analyzer) + 0.75 (Analyzer). Score = 0.80.
2. **Other change** (Rejected, score -0.10): Commit bfcd72e048 ("Explain the order lookup") landed in the window before the incident and may have caused it.
   - Supporting: E5. Contradicting: E6, E7.
   - Supporting: 0.90 (Commit). Contradicting: 0.25 (Analyzer) + 0.75 (Analyzer). Score = -0.10.
3. **Other change** (Rejected, score -0.10): Commit 1a360157a7 ("Stream large reports") landed in the window before the incident and may have caused it.
   - Supporting: E3. Contradicting: E6, E7.
   - Supporting: 0.90 (Commit). Contradicting: 0.25 (Analyzer) + 0.75 (Analyzer). Score = -0.10.

## Next steps

- Check the health and recent changes of the services and dependencies the failing requests call.

## Evidence

| Ref | Type | Title | Source | Reliability | Origin |
|---|---|---|---|---|---|
| E1 | Log | 170 records from reporting: "Unhandled exception while handling GET /orders/{id}: Npgsql.PostgresException (<n>x8<n>): <n>: remaining connection slo…" | log_records/dbd48e8e-e933-4919-9a84-ada49aeaaae6 | 0.90 | Demo |
| E2 | Log | 170 records from reporting: "GET /orders/{id} <n> <n>ms" | log_records/b322c8ae-2499-400f-92d5-4debd556513b | 0.90 | Demo |
| E3 | Commit | Commit 1a360157a7: Stream large reports | local:l02@1a360157a7b5d08d6d9bf9a098c0d244c96b4702 | 0.90 | Demo |
| E4 | SourceFile | Source of Reporting.Data.IConnectionPool.Open at bfcd72e048 | local:l02@bfcd72e048e11782568e60286eac2d0ea71911bb:src/Reporting/Data/Connections.cs#L10-L10 | 0.95 | Demo |
| E5 | Commit | Commit bfcd72e048: Explain the order lookup | local:l02@bfcd72e048e11782568e60286eac2d0ea71911bb | 0.90 | Demo |
| E6 | Analyzer | Stack frame maps to Reporting.Data.IConnectionPool.Open (src/Reporting/Data/Connections.cs:10) | local:l02@bfcd72e048e11782568e60286eac2d0ea71911bb:src/Reporting/Data/Connections.cs#L10-L10 | 0.25 | Demo |
| E7 | Analyzer | Stack frame maps to Reporting.Data.OrderStore.Find (src/Reporting/Data/OrderStore.cs:6) | local:l02@bfcd72e048e11782568e60286eac2d0ea71911bb:src/Reporting/Data/OrderStore.cs#L6-L10 | 0.75 | Demo |
| E8 | SourceFile | Source of Reporting.Data.OrderStore.Find at bfcd72e048 | local:l02@bfcd72e048e11782568e60286eac2d0ea71911bb:src/Reporting/Data/OrderStore.cs#L6-L10 | 0.95 | Demo |

## Limitations

- triage: No recorded model run matches this triage input (request key 7e759d2dc8ee). Replay mode never calls a model, so no model output is available. Record a run in live mode or configure a live model.
- log investigator: Only error and fatal records are grouped. Warnings and slow requests are not analysed as errors.
- metrics investigator: No Prometheus is connected to this project. Connect it on the Integrations page to compare metrics with the incident time.
- deployment investigator: No CI/CD source is connected to this project. Connect GitHub Actions, GitLab CI, Azure Pipelines or Jenkins on the Integrations page.
- code investigator: Line ranges of suspect symbols are taken at the head commit. Later commits can shift lines, so a change detected in an older commit is approximate.
- test runner: The code investigator found no commit in the window that changed a symbol named by the stack frames.
- analyst critic: Some or all evidence is DEMO DATA from the demo fixtures, not live evidence.
- analyst critic: Tests were not run: No tests were run: there is no suspect commit to test.
