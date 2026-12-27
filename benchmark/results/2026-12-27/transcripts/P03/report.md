# Incident report: Shipping labels cannot be printed (BENCHMARK DATA)

> **DEMO DATA.** This report is built from demo fixtures, not live evidence.

- Severity: High
- Start: 2026-11-10T10:25:00+00:00
- Generated: 2026-12-27T17:47:56.562897Z by HauntOps from stored records. No model wrote this report.

## Summary

Leading hypothesis: release, proposed, investigative score 1.40. A deployment or release shortly before the errors changed something besides application code (configuration, dependency versions or infrastructure).

The investigative score orders hypotheses by the reliability of supporting minus contradicting evidence. It is not a probability.

## What is known

- 189 records from crm: "Unhandled error on GET /labels/{order} Traceback (most recent call last): File <str>, line <n>, in shipping_label retur…" (E1)
- Records mentioning a deployment or release (1) (E2)

## What remains unknown

- Deployment records listing what the release contained.
- No affected service was specified on the incident.
- Metrics (error rate, latency, saturation) for the affected services.
- Deployment records (CI/CD) for the day before the incident.
- Deployment records are not connected, so it is unknown which of these commits were running at the incident.
- A test result that reproduces the failure.

## Timeline

- 2026-11-10T09:40:00Z: Commit 789e1c3765: Load addresses lazily (E5)
- 2026-11-10T10:20:00Z: Log records mention a deployment or release (E2)
- 2026-11-10T10:22:16Z: First error of group: 189 records from crm: "Unhandled error on GET /labels/{order} Traceback (most recent call last): File <str>, line <n>, in shipping_label retur…" (E1)
- 2026-11-10T10:22:16Z: First error of group: 189 records from crm: "GET /labels/{order} <n> <n>ms" (E3)
- 2026-11-10T10:25:00Z: Incident start (as reported)

## Hypotheses

1. **Release** (Proposed, score 1.40): A deployment or release shortly before the errors changed something besides application code (configuration, dependency versions or infrastructure).
   - Supporting: E2, E1. Contradicting: none.
   - Supporting: 0.50 (Log) + 0.90 (Log). Contradicting: 0. Score = 1.40.
2. **Other change** (Rejected, score -0.80): Commit 789e1c3765 ("Load addresses lazily") landed in the window before the incident and may have caused it.
   - Supporting: E5. Contradicting: E4, E8.
   - Supporting: 0.90 (Commit). Contradicting: 0.85 (Analyzer) + 0.85 (Analyzer). Score = -0.80.
3. **Outside the repository** (Rejected, score -0.80): The errors originate outside this repository: in a dependency, the runtime, the database or another service.
   - Supporting: E3. Contradicting: E4, E8.
   - Supporting: 0.90 (Log). Contradicting: 0.85 (Analyzer) + 0.85 (Analyzer). Score = -0.80.

## Next steps

- Compare configuration and dependency versions between the previous and the current release.
- Connect deployment records (CI/CD) so release contents can be checked.

## Evidence

| Ref | Type | Title | Source | Reliability | Origin |
|---|---|---|---|---|---|
| E1 | Log | 189 records from crm: "Unhandled error on GET /labels/{order} Traceback (most recent call last): File <str>, line <n>, in shipping_label retur…" | log_records/4ceeed38-2f37-4b06-a11a-e01a496b0dec | 0.90 | Demo |
| E2 | Log | Records mentioning a deployment or release (1) | log_records/4b5e3783-d8c4-409d-9dd2-8b55b112097e | 0.50 | Demo |
| E3 | Log | 189 records from crm: "GET /labels/{order} <n> <n>ms" | log_records/d5b3a285-f4a0-48dc-b946-a94cf30bc1d9 | 0.90 | Demo |
| E4 | Analyzer | Stack frame maps to crm.formatting.address_lines (crm/formatting.py:1) | local:p03@789e1c37651b9534aa13111b5c64833eb1b102cb:crm/formatting.py#L1-L3 | 0.85 | Demo |
| E5 | Commit | Commit 789e1c3765: Load addresses lazily | local:p03@789e1c37651b9534aa13111b5c64833eb1b102cb | 0.90 | Demo |
| E6 | SourceFile | Source of crm.formatting.address_lines at 789e1c3765 | local:p03@789e1c37651b9534aa13111b5c64833eb1b102cb:crm/formatting.py#L1-L3 | 0.95 | Demo |
| E7 | SourceFile | Source of crm.labels.shipping_label at 789e1c3765 | local:p03@789e1c37651b9534aa13111b5c64833eb1b102cb:crm/labels.py#L5-L6 | 0.95 | Demo |
| E8 | Analyzer | Stack frame maps to crm.labels.shipping_label (crm/labels.py:5) | local:p03@789e1c37651b9534aa13111b5c64833eb1b102cb:crm/labels.py#L5-L6 | 0.85 | Demo |

## Limitations

- triage: No recorded model run matches this triage input (request key 1295e8522b52). Replay mode never calls a model, so no model output is available. Record a run in live mode or configure a live model.
- log investigator: Only error and fatal records are grouped. Warnings and slow requests are not analysed as errors.
- metrics investigator: No Prometheus is connected to this project. Connect it on the Integrations page to compare metrics with the incident time.
- deployment investigator: No CI/CD source is connected to this project. Connect GitHub Actions, GitLab CI, Azure Pipelines or Jenkins on the Integrations page.
- code investigator: Line ranges of suspect symbols are taken at the head commit. Later commits can shift lines, so a change detected in an older commit is approximate.
- test runner: The code investigator found no commit in the window that changed a symbol named by the stack frames.
- analyst critic: Some or all evidence is DEMO DATA from the demo fixtures, not live evidence.
- analyst critic: Tests were not run: No tests were run: there is no suspect commit to test.
