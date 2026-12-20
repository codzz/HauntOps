# Incident report: Billing requests time out (BENCHMARK DATA)

> **DEMO DATA.** This report is built from demo fixtures, not live evidence.

- Severity: High
- Start: 2026-11-20T11:20:00+00:00
- Generated: 2026-12-20T17:42:43.538737Z by HauntOps from stored records. No model wrote this report.

## Summary

Leading hypothesis: release, proposed, investigative score 1.40. A deployment or release shortly before the errors changed something besides application code (configuration, dependency versions or infrastructure).

The investigative score orders hypotheses by the reliability of supporting minus contradicting evidence. It is not a probability.

## What is known

- 136 records from billing: "Unhandled exception while handling GET /api/invoices/{id}: Npgsql.NpgsqlException: The connection pool has been exhaust…" (E1)
- Records mentioning a deployment or release (1) (E2)

## What remains unknown

- Deployment records listing what the release contained.
- No affected service was specified on the incident.
- Metrics (error rate, latency, saturation) for the affected services.
- Deployment records (CI/CD) for the day before the incident.
- Deployment records are not connected, so it is unknown which of these commits were running at the incident.
- A test result that reproduces the failure.

## Timeline

- 2026-11-19T14:10:00Z: Commit d0200d16b3: Add a health check endpoint (E6)
- 2026-11-20T10:50:00Z: Commit 103337c43c: Lower pool size for staging (E7)
- 2026-11-20T11:14:00Z: Log records mention a deployment or release (E2)
- 2026-11-20T11:17:14Z: First error of group: 136 records from billing: "Unhandled exception while handling GET /api/invoices/{id}: Npgsql.NpgsqlException: The connection pool has been exhaust…" (E1)
- 2026-11-20T11:17:29Z: First error of group: 136 records from billing: "GET /api/invoices/{id} <n> <n>ms" (E3)
- 2026-11-20T11:20:00Z: Incident start (as reported)

## Hypotheses

1. **Release** (Proposed, score 1.40): A deployment or release shortly before the errors changed something besides application code (configuration, dependency versions or infrastructure).
   - Supporting: E2, E1. Contradicting: none.
   - Supporting: 0.50 (Log) + 0.90 (Log). Contradicting: 0. Score = 1.40.
2. **Other change** (Challenged, score 0.15): Commit 103337c43c ("Lower pool size for staging") landed in the window before the incident and may have caused it.
   - Supporting: E7. Contradicting: E5.
   - Supporting: 0.90 (Commit). Contradicting: 0.75 (Analyzer). Score = 0.15.
3. **Other change** (Challenged, score 0.15): Commit d0200d16b3 ("Add a health check endpoint") landed in the window before the incident and may have caused it.
   - Supporting: E6. Contradicting: E5.
   - Supporting: 0.90 (Commit). Contradicting: 0.75 (Analyzer). Score = 0.15.
4. **Outside the repository** (Challenged, score 0.15): The errors originate outside this repository: in a dependency, the runtime, the database or another service.
   - Supporting: E3. Contradicting: E5.
   - Supporting: 0.90 (Log). Contradicting: 0.75 (Analyzer). Score = 0.15.

## Next steps

- Compare configuration and dependency versions between the previous and the current release.
- Connect deployment records (CI/CD) so release contents can be checked.

## Evidence

| Ref | Type | Title | Source | Reliability | Origin |
|---|---|---|---|---|---|
| E1 | Log | 136 records from billing: "Unhandled exception while handling GET /api/invoices/{id}: Npgsql.NpgsqlException: The connection pool has been exhaust…" | log_records/b8384277-26eb-488d-86af-bc4e0892a4dc | 0.90 | Demo |
| E2 | Log | Records mentioning a deployment or release (1) | log_records/dac3bdaa-61d0-49a7-8a47-d893b768ba5a | 0.50 | Demo |
| E3 | Log | 136 records from billing: "GET /api/invoices/{id} <n> <n>ms" | log_records/09b8cfe5-9202-45dd-9615-416872e7f6d9 | 0.90 | Demo |
| E4 | SourceFile | Source of Billing.Data.InvoiceRepository.GetAsync at 103337c43c | local:b06@103337c43cf6149e19982173397a3ed3bb7f3b3b:src/Billing/Data/InvoiceRepository.cs#L12-L13 | 0.95 | Demo |
| E5 | Analyzer | Stack frame maps to Billing.Data.InvoiceRepository.GetAsync (src/Billing/Data/InvoiceRepository.cs:12) | local:b06@103337c43cf6149e19982173397a3ed3bb7f3b3b:src/Billing/Data/InvoiceRepository.cs#L12-L13 | 0.75 | Demo |
| E6 | Commit | Commit d0200d16b3: Add a health check endpoint | local:b06@d0200d16b35a0c96aa86bdbc5bcf2a0223613904 | 0.90 | Demo |
| E7 | Commit | Commit 103337c43c: Lower pool size for staging | local:b06@103337c43cf6149e19982173397a3ed3bb7f3b3b | 0.90 | Demo |

## Limitations

- triage: No recorded model run matches this triage input (request key 2c11c87f09ee). Replay mode never calls a model, so no model output is available. Record a run in live mode or configure a live model.
- log investigator: Only error and fatal records are grouped. Warnings and slow requests are not analysed as errors.
- metrics investigator: No Prometheus is connected to this project. Connect it on the Integrations page to compare metrics with the incident time.
- deployment investigator: No CI/CD source is connected to this project. Connect GitHub Actions, GitLab CI, Azure Pipelines or Jenkins on the Integrations page.
- code investigator: Line ranges of suspect symbols are taken at the head commit. Later commits can shift lines, so a change detected in an older commit is approximate.
- test runner: The code investigator found no commit in the window that changed a symbol named by the stack frames.
- analyst critic: Some or all evidence is DEMO DATA from the demo fixtures, not live evidence.
- analyst critic: Tests were not run: No tests were run: there is no suspect commit to test.
