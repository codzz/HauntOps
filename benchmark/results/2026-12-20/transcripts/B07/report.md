# Incident report: Account pages time out everywhere (BENCHMARK DATA)

> **DEMO DATA.** This report is built from demo fixtures, not live evidence.

- Severity: Critical
- Start: 2026-11-23T03:10:00+00:00
- Generated: 2026-12-20T17:42:43.634811Z by HauntOps from stored records. No model wrote this report.

## Summary

Leading hypothesis: release, proposed, investigative score 1.40. A deployment or release shortly before the errors changed something besides application code (configuration, dependency versions or infrastructure).

The investigative score orders hypotheses by the reliability of supporting minus contradicting evidence. It is not a probability.

## What is known

- 186 records from accounts: "Unhandled exception while handling GET /api/accounts/{id}: Microsoft.Data.SqlClient.SqlException (<n>x8<n>): Execution …" (E1)
- Records mentioning a deployment or release (1) (E3)

## What remains unknown

- Deployment records listing what the release contained.
- No affected service was specified on the incident.
- Metrics (error rate, latency, saturation) for the affected services.
- Deployment records (CI/CD) for the day before the incident.
- Deployment records are not connected, so it is unknown which of these commits were running at the incident.
- A test result that reproduces the failure.

## Timeline

- 2026-11-23T02:40:00Z: Commit 9b0c8fcfe7: Switch to structured JSON logs (E7)
- 2026-11-23T02:55:00Z: Log records mention a deployment or release (E3)
- 2026-11-23T03:08:07Z: First error of group: 186 records from accounts: "Unhandled exception while handling GET /api/accounts/{id}: Microsoft.Data.SqlClient.SqlException (<n>x8<n>): Execution …" (E1)
- 2026-11-23T03:08:37Z: First error of group: 138 records from accounts: "GET /api/accounts/{id} <n> <n>ms" (E4)
- 2026-11-23T03:09:06Z: First error of group: 48 records from accounts: "PUT /api/accounts/{id} <n> <n>ms" (E2)
- 2026-11-23T03:10:00Z: Incident start (as reported)

## Hypotheses

1. **Release** (Proposed, score 1.40): A deployment or release shortly before the errors changed something besides application code (configuration, dependency versions or infrastructure).
   - Supporting: E3, E1. Contradicting: none.
   - Supporting: 0.50 (Log) + 0.90 (Log). Contradicting: 0. Score = 1.40.
2. **Outside the repository** (Challenged, score 1.05): The errors originate outside this repository: in a dependency, the runtime, the database or another service.
   - Supporting: E2, E4. Contradicting: E5.
   - Supporting: 0.90 (Log) + 0.90 (Log). Contradicting: 0.75 (Analyzer). Score = 1.05.
3. **Other change** (Challenged, score 0.15): Commit 9b0c8fcfe7 ("Switch to structured JSON logs") landed in the window before the incident and may have caused it.
   - Supporting: E7. Contradicting: E5.
   - Supporting: 0.90 (Commit). Contradicting: 0.75 (Analyzer). Score = 0.15.

## Next steps

- Compare configuration and dependency versions between the previous and the current release.
- Connect deployment records (CI/CD) so release contents can be checked.

## Evidence

| Ref | Type | Title | Source | Reliability | Origin |
|---|---|---|---|---|---|
| E1 | Log | 186 records from accounts: "Unhandled exception while handling GET /api/accounts/{id}: Microsoft.Data.SqlClient.SqlException (<n>x8<n>): Execution …" | log_records/7bd56720-dbb9-4c67-8c54-9a20d7388052 | 0.90 | Demo |
| E2 | Log | 48 records from accounts: "PUT /api/accounts/{id} <n> <n>ms" | log_records/00c6f1ed-7936-43ae-8748-456d7f15a5ca | 0.90 | Demo |
| E3 | Log | Records mentioning a deployment or release (1) | log_records/3d572c4a-597b-4dc2-8d7c-cdea5a3c0863 | 0.50 | Demo |
| E4 | Log | 138 records from accounts: "GET /api/accounts/{id} <n> <n>ms" | log_records/46558f77-b5ca-420c-8c00-58e9ca0cce47 | 0.90 | Demo |
| E5 | Analyzer | Stack frame maps to Accounts.Data.AccountStore.Find (src/Accounts/Data/AccountStore.cs:12) | local:b07@9b0c8fcfe7a9b456bc564ae095c15be01a0ca484:src/Accounts/Data/AccountStore.cs#L12-L12 | 0.75 | Demo |
| E6 | SourceFile | Source of Accounts.Data.AccountStore.Find at 9b0c8fcfe7 | local:b07@9b0c8fcfe7a9b456bc564ae095c15be01a0ca484:src/Accounts/Data/AccountStore.cs#L12-L12 | 0.95 | Demo |
| E7 | Commit | Commit 9b0c8fcfe7: Switch to structured JSON logs | local:b07@9b0c8fcfe7a9b456bc564ae095c15be01a0ca484 | 0.90 | Demo |

## Limitations

- triage: No recorded model run matches this triage input (request key 783a45d3c259). Replay mode never calls a model, so no model output is available. Record a run in live mode or configure a live model.
- log investigator: Only error and fatal records are grouped. Warnings and slow requests are not analysed as errors.
- metrics investigator: No Prometheus is connected to this project. Connect it on the Integrations page to compare metrics with the incident time.
- deployment investigator: No CI/CD source is connected to this project. Connect GitHub Actions, GitLab CI, Azure Pipelines or Jenkins on the Integrations page.
- code investigator: Line ranges of suspect symbols are taken at the head commit. Later commits can shift lines, so a change detected in an older commit is approximate.
- test runner: The code investigator found no commit in the window that changed a symbol named by the stack frames.
- analyst critic: Some or all evidence is DEMO DATA from the demo fixtures, not live evidence.
- analyst critic: Tests were not run: No tests were run: there is no suspect commit to test.
