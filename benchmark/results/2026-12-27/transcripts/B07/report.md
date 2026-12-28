# Incident report: Account pages time out everywhere (BENCHMARK DATA)

> **DEMO DATA.** This report is built from demo fixtures, not live evidence.

- Severity: Critical
- Start: 2026-11-23T03:10:00+00:00
- Generated: 2026-12-27T17:47:37.997330Z by HauntOps from stored records. No model wrote this report.

## Summary

Leading hypothesis: outside the repository, challenged, investigative score 1.95. The errors originate outside this repository: the database was unavailable or did not answer. The log says: "Unhandled exception while handling GET /api/accounts/{id}: Microsoft.Data.SqlClient.SqlException (0x80131904): Execution Timeout Expired. The timeout period elapsed prior to completion of the operati…".

The investigative score orders hypotheses by the reliability of supporting minus contradicting evidence. It is not a probability.

## What is known

- 186 records from accounts: "Unhandled exception while handling GET /api/accounts/{id}: Microsoft.Data.SqlClient.SqlException (<n>x8<n>): Execution …" (E4)
- 48 records from accounts: "PUT /api/accounts/{id} <n> <n>ms" (E2)
- 138 records from accounts: "GET /api/accounts/{id} <n> <n>ms" (E3)

## What remains unknown

- No affected service was specified on the incident.
- Metrics (error rate, latency, saturation) for the affected services.
- Deployment records (CI/CD) for the day before the incident.
- Deployment records are not connected, so it is unknown which of these commits were running at the incident.
- A test result that reproduces the failure.

## Timeline

- 2026-11-23T02:40:00Z: Commit 9b0c8fcfe7: Switch to structured JSON logs (E5)
- 2026-11-23T02:55:00Z: Log records mention a deployment or release (E1)
- 2026-11-23T03:08:07Z: First error of group: 186 records from accounts: "Unhandled exception while handling GET /api/accounts/{id}: Microsoft.Data.SqlClient.SqlException (<n>x8<n>): Execution …" (E4)
- 2026-11-23T03:08:37Z: First error of group: 138 records from accounts: "GET /api/accounts/{id} <n> <n>ms" (E3)
- 2026-11-23T03:09:06Z: First error of group: 48 records from accounts: "PUT /api/accounts/{id} <n> <n>ms" (E2)
- 2026-11-23T03:10:00Z: Incident start (as reported)

## Hypotheses

1. **Outside the repository** (Challenged, score 1.95): The errors originate outside this repository: the database was unavailable or did not answer. The log says: "Unhandled exception while handling GET /api/accounts/{id}: Microsoft.Data.SqlClient.SqlException (0x80131904): Execution Timeout Expired. The timeout period elapsed prior to completion of the operati…".
   - Supporting: E4, E2, E3. Contradicting: E6.
   - Supporting: 0.90 (Log) + 0.90 (Log) + 0.90 (Log). Contradicting: 0.75 (Analyzer). Score = 1.95.
2. **Release** (Proposed, score 1.40): A deployment or release shortly before the errors changed something besides application code (configuration, dependency versions or infrastructure).
   - Supporting: E1, E2. Contradicting: none.
   - Supporting: 0.50 (Log) + 0.90 (Log). Contradicting: 0. Score = 1.40.
3. **Other change** (Challenged, score 0.15): Commit 9b0c8fcfe7 ("Switch to structured JSON logs") landed in the window before the incident and may have caused it.
   - Supporting: E5. Contradicting: E6.
   - Supporting: 0.90 (Commit). Contradicting: 0.75 (Analyzer). Score = 0.15.

## Next steps

- Check the health and recent changes of the services and dependencies the failing requests call.

## Evidence

| Ref | Type | Title | Source | Reliability | Origin |
|---|---|---|---|---|---|
| E1 | Log | Records mentioning a deployment or release (1) | log_records/e54009cf-2d5e-4ae8-84f1-e376da703eaa | 0.50 | Demo |
| E2 | Log | 48 records from accounts: "PUT /api/accounts/{id} <n> <n>ms" | log_records/537b01a3-79c9-4c1e-83b1-f18defb18588 | 0.90 | Demo |
| E3 | Log | 138 records from accounts: "GET /api/accounts/{id} <n> <n>ms" | log_records/820050ae-089b-4486-8e8d-efd10e56aed3 | 0.90 | Demo |
| E4 | Log | 186 records from accounts: "Unhandled exception while handling GET /api/accounts/{id}: Microsoft.Data.SqlClient.SqlException (<n>x8<n>): Execution …" | log_records/85e3aae9-686d-4549-b953-4511054189c8 | 0.90 | Demo |
| E5 | Commit | Commit 9b0c8fcfe7: Switch to structured JSON logs | local:b07@9b0c8fcfe7a9b456bc564ae095c15be01a0ca484 | 0.90 | Demo |
| E6 | Analyzer | Stack frame maps to Accounts.Data.AccountStore.Find (src/Accounts/Data/AccountStore.cs:12) | local:b07@9b0c8fcfe7a9b456bc564ae095c15be01a0ca484:src/Accounts/Data/AccountStore.cs#L12-L12 | 0.75 | Demo |
| E7 | SourceFile | Source of Accounts.Data.AccountStore.Find at 9b0c8fcfe7 | local:b07@9b0c8fcfe7a9b456bc564ae095c15be01a0ca484:src/Accounts/Data/AccountStore.cs#L12-L12 | 0.95 | Demo |

## Limitations

- triage: No recorded model run matches this triage input (request key 783a45d3c259). Replay mode never calls a model, so no model output is available. Record a run in live mode or configure a live model.
- log investigator: Only error and fatal records are grouped. Warnings and slow requests are not analysed as errors.
- metrics investigator: No Prometheus is connected to this project. Connect it on the Integrations page to compare metrics with the incident time.
- deployment investigator: No CI/CD source is connected to this project. Connect GitHub Actions, GitLab CI, Azure Pipelines or Jenkins on the Integrations page.
- code investigator: Line ranges of suspect symbols are taken at the head commit. Later commits can shift lines, so a change detected in an older commit is approximate.
- test runner: The code investigator found no commit in the window that changed a symbol named by the stack frames.
- analyst critic: Some or all evidence is DEMO DATA from the demo fixtures, not live evidence.
- analyst critic: Tests were not run: No tests were run: there is no suspect commit to test.
