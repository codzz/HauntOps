# Incident report: Order pages fail more and more often (BENCHMARK DATA)

> **DEMO DATA.** This report is built from demo fixtures, not live evidence.

- Severity: Critical
- Start: 2026-12-11T14:00:00+00:00
- Generated: 2026-12-28T16:21:08.448356Z by HauntOps from stored records. No model wrote this report.

## Summary

Leading hypothesis: code change, proposed, investigative score 3.15. Commit bfcd72e048 changed Reporting.Data.OrderStore.Find, which the failing requests' stack frames pass through. The change may have introduced the error.

The investigative score orders hypotheses by the reliability of supporting minus contradicting evidence. It is not a probability.

## What is known

- Commit bfcd72e048: Explain the order lookup (E3)
- 170 records from reporting: "Unhandled exception while handling GET /orders/{id}: Npgsql.PostgresException (<n>x8<n>): <n>: remaining connection slo…" (E2)
- Stack frame maps to Reporting.Data.OrderStore.Find (src/Reporting/Data/OrderStore.cs:6) (E5)
- 0 matching error record(s) from reporting in the 24 hours before commit bfcd72e048 (E10)

## What remains unknown

- A test run that shows the failure at the commit and its absence before it.
- No affected service was specified on the incident.
- No log record mentions a deployment or release in the window; the deployment investigator reads CI/CD records.
- Metrics (error rate, latency, saturation) for the affected services.
- Deployment records (CI/CD) for the day before the incident.
- Deployment records are not connected, so it is unknown which of these commits were running at the incident.

## Timeline

- 2026-12-11T12:30:00Z: Commit 1a360157a7: Stream large reports (E8)
- 2026-12-11T13:10:00Z: Commit bfcd72e048: Explain the order lookup (E3)
- 2026-12-11T14:00:00Z: Incident start (as reported)
- 2026-12-11T14:05:07Z: First error of group: 170 records from reporting: "GET /orders/{id} <n> <n>ms" (E1)
- 2026-12-11T14:05:07Z: First error of group: 170 records from reporting: "Unhandled exception while handling GET /orders/{id}: Npgsql.PostgresException (<n>x8<n>): <n>: remaining connection slo…" (E2)

## Hypotheses

1. **Code change** (Proposed, score 3.15): Commit bfcd72e048 changed Reporting.Data.OrderStore.Find, which the failing requests' stack frames pass through. The change may have introduced the error.
   - Supporting: E3, E5, E2, E10. Contradicting: none.
   - Supporting: 0.90 (Commit) + 0.75 (Analyzer) + 0.90 (Log) + 0.60 (Log). Contradicting: 0. Score = 3.15.
2. **Outside the repository** (Challenged, score 0.80): The errors originate outside this repository: the database was unavailable or did not answer. The log says: "Unhandled exception while handling GET /orders/{id}: Npgsql.PostgresException (0x80004005): 53300: remaining connection slots are reserved for roles with the SUPERUSER attribute".
   - Supporting: E2, E1. Contradicting: E5, E7.
   - Supporting: 0.90 (Log) + 0.90 (Log). Contradicting: 0.75 (Analyzer) + 0.25 (Analyzer). Score = 0.80.
3. **Other change** (Rejected, score -0.10): Commit 1a360157a7 ("Stream large reports") landed in the window before the incident and may have caused it.
   - Supporting: E8. Contradicting: E5, E7.
   - Supporting: 0.90 (Commit). Contradicting: 0.75 (Analyzer) + 0.25 (Analyzer). Score = -0.10.

## Test runs

- suspect bfcd72e048: dotnet-test Passed (2 passed, 0 failed)
- parent 1a360157a7: dotnet-test Passed (2 passed, 0 failed)

## Next steps

- Review the diff of bfcd72e048 for Reporting.Data.OrderStore.Find.
- Revert or patch the change in a staging environment and confirm the error stops.
- Add a test that reproduces the failing input if none exists.

## Evidence

| Ref | Type | Title | Source | Reliability | Origin |
|---|---|---|---|---|---|
| E1 | Log | 170 records from reporting: "GET /orders/{id} <n> <n>ms" | log_records/eb396d4f-dc61-4751-89a2-d1180657e0b8 | 0.90 | Demo |
| E2 | Log | 170 records from reporting: "Unhandled exception while handling GET /orders/{id}: Npgsql.PostgresException (<n>x8<n>): <n>: remaining connection slo…" | log_records/cd527246-46ad-44b2-9cc7-d8a1f16d88f7 | 0.90 | Demo |
| E3 | Commit | Commit bfcd72e048: Explain the order lookup | local:l02@bfcd72e048e11782568e60286eac2d0ea71911bb | 0.90 | Demo |
| E4 | SourceFile | Source of Reporting.Data.OrderStore.Find at bfcd72e048 | local:l02@bfcd72e048e11782568e60286eac2d0ea71911bb:src/Reporting/Data/OrderStore.cs#L6-L10 | 0.95 | Demo |
| E5 | Analyzer | Stack frame maps to Reporting.Data.OrderStore.Find (src/Reporting/Data/OrderStore.cs:6) | local:l02@bfcd72e048e11782568e60286eac2d0ea71911bb:src/Reporting/Data/OrderStore.cs#L6-L10 | 0.75 | Demo |
| E6 | SourceFile | Source of Reporting.Data.IConnectionPool.Open at bfcd72e048 | local:l02@bfcd72e048e11782568e60286eac2d0ea71911bb:src/Reporting/Data/Connections.cs#L10-L10 | 0.95 | Demo |
| E7 | Analyzer | Stack frame maps to Reporting.Data.IConnectionPool.Open (src/Reporting/Data/Connections.cs:10) | local:l02@bfcd72e048e11782568e60286eac2d0ea71911bb:src/Reporting/Data/Connections.cs#L10-L10 | 0.25 | Demo |
| E8 | Commit | Commit 1a360157a7: Stream large reports | local:l02@1a360157a7b5d08d6d9bf9a098c0d244c96b4702 | 0.90 | Demo |
| E9 | Reproduction | Tests pass at bfcd72e048 and at its parent | test_runs/99e5fcf9-e478-4fce-a493-2636a842d170 | 0.70 | Demo |
| E10 | Log | 0 matching error record(s) from reporting in the 24 hours before commit bfcd72e048 |  | 0.60 | Demo |

## Limitations

- triage: No recorded model run matches this triage input (request key 7e759d2dc8ee). Replay mode never calls a model, so no model output is available. Record a run in live mode or configure a live model.
- log investigator: Only error and fatal records are grouped. Warnings and slow requests are not analysed as errors.
- metrics investigator: No Prometheus is connected to this project. Connect it on the Integrations page to compare metrics with the incident time.
- deployment investigator: No CI/CD source is connected to this project. Connect GitHub Actions, GitLab CI, Azure Pipelines or Jenkins on the Integrations page.
- code investigator: Line ranges of suspect symbols are taken at the head commit. Later commits can shift lines, so a change detected in an older commit is approximate.
- test runner: Only packages pre-restored in the sandbox image are available; the sandbox has no network.
- analyst critic: Some or all evidence is DEMO DATA from the demo fixtures, not live evidence.
