# Incident report: Basket page fails for new sessions (BENCHMARK DATA)

> **DEMO DATA.** This report is built from demo fixtures, not live evidence.

- Severity: Medium
- Start: 2026-11-07T15:10:00+00:00
- Generated: 2026-12-20T17:43:00.209013Z by HauntOps from stored records. No model wrote this report.

## Summary

Leading hypothesis: code change, supported, investigative score 4.20. Commit 8e01d5f399 changed pricing.discounts.bulk_rate, which the failing requests' stack frames pass through. The change may have introduced the error.

The investigative score orders hypotheses by the reliability of supporting minus contradicting evidence. It is not a probability.

## What is known

- Tests fail at 8e01d5f399 and pass at its parent (E8)
- Commit 8e01d5f399: Bulk discount by average item price (E7)
- 65 records from pricing: "Unhandled error on POST /basket/price Traceback (most recent call last): File <str>, line <n>, in bulk_rate average = f…" (E2)
- Stack frame maps to pricing.discounts.bulk_rate (pricing/discounts.py:4) (E5)
- 0 matching error record(s) from pricing in the 24 hours before commit 8e01d5f399 (E9)

## What remains unknown

- No affected service was specified on the incident.
- Metrics (error rate, latency, saturation) for the affected services.
- Deployment records (CI/CD) for the day before the incident.
- Deployment records are not connected, so it is unknown which of these commits were running at the incident.

## Timeline

- 2026-11-06T12:00:00Z: Commit bbfec80438: Add campaign banner text (E6)
- 2026-11-07T14:30:00Z: Commit 8e01d5f399: Bulk discount by average item price (E7)
- 2026-11-07T15:06:00Z: Log records mention a deployment or release (E3)
- 2026-11-07T15:08:41Z: First error of group: 65 records from pricing: "POST /basket/price <n> <n>ms" (E1)
- 2026-11-07T15:08:41Z: First error of group: 65 records from pricing: "Unhandled error on POST /basket/price Traceback (most recent call last): File <str>, line <n>, in bulk_rate average = f…" (E2)
- 2026-11-07T15:10:00Z: Incident start (as reported)

## Hypotheses

1. **Code change** (Supported, score 4.20): Commit 8e01d5f399 changed pricing.discounts.bulk_rate, which the failing requests' stack frames pass through. The change may have introduced the error.
   - Supporting: E7, E5, E2, E8, E9. Contradicting: none.
   - Supporting: 0.90 (Commit) + 0.85 (Analyzer) + 0.90 (Log) + 0.95 (Reproduction) + 0.60 (Log). Contradicting: 0. Score = 4.20.
2. **Release** (Challenged, score 0.45): A deployment or release shortly before the errors changed something besides application code (configuration, dependency versions or infrastructure).
   - Supporting: E3, E1. Contradicting: E8.
   - Supporting: 0.50 (Log) + 0.90 (Log). Contradicting: 0.95 (Reproduction). Score = 0.45.
3. **Other change** (Challenged, score 0.05): Commit bbfec80438 ("Add campaign banner text") landed in the window before the incident and may have caused it.
   - Supporting: E6. Contradicting: E5.
   - Supporting: 0.90 (Commit). Contradicting: 0.85 (Analyzer). Score = 0.05.
4. **Outside the repository** (Challenged, score 0.05): The errors originate outside this repository: in a dependency, the runtime, the database or another service.
   - Supporting: E1. Contradicting: E5.
   - Supporting: 0.90 (Log). Contradicting: 0.85 (Analyzer). Score = 0.05.

## Test runs

- suspect 8e01d5f399: pytest Failed (1 passed, 1 failed)
- parent bbfec80438: pytest Passed (2 passed, 0 failed)

## Next steps

- Review the diff of 8e01d5f399 for pricing.discounts.bulk_rate.
- Revert or patch the change in a staging environment and confirm the error stops.
- Add a test that reproduces the failing input if none exists.

## Evidence

| Ref | Type | Title | Source | Reliability | Origin |
|---|---|---|---|---|---|
| E1 | Log | 65 records from pricing: "POST /basket/price <n> <n>ms" | log_records/7fbeef42-611f-4e5a-a6e7-cbe574aefe95 | 0.90 | Demo |
| E2 | Log | 65 records from pricing: "Unhandled error on POST /basket/price Traceback (most recent call last): File <str>, line <n>, in bulk_rate average = f…" | log_records/d6568666-e4bd-4473-af45-534083192de7 | 0.90 | Demo |
| E3 | Log | Records mentioning a deployment or release (1) | log_records/03cc9bdb-6ad0-498e-a7a3-0687558d08f6 | 0.50 | Demo |
| E4 | SourceFile | Source of pricing.discounts.bulk_rate at 8e01d5f399 | local:p02@8e01d5f39993ac80fd43b7ec3242939c52b95da0:pricing/discounts.py#L4-L11 | 0.95 | Demo |
| E5 | Analyzer | Stack frame maps to pricing.discounts.bulk_rate (pricing/discounts.py:4) | local:p02@8e01d5f39993ac80fd43b7ec3242939c52b95da0:pricing/discounts.py#L4-L11 | 0.85 | Demo |
| E6 | Commit | Commit bbfec80438: Add campaign banner text | local:p02@bbfec80438e3cbd3dfde062d06e5ea14156e8e53 | 0.90 | Demo |
| E7 | Commit | Commit 8e01d5f399: Bulk discount by average item price | local:p02@8e01d5f39993ac80fd43b7ec3242939c52b95da0 | 0.90 | Demo |
| E8 | Reproduction | Tests fail at 8e01d5f399 and pass at its parent | test_runs/27f649e6-1052-462b-bece-7ec8a7e5d92e | 0.95 | Demo |
| E9 | Log | 0 matching error record(s) from pricing in the 24 hours before commit 8e01d5f399 |  | 0.60 | Demo |

## Limitations

- triage: No recorded model run matches this triage input (request key 7e0a88414af9). Replay mode never calls a model, so no model output is available. Record a run in live mode or configure a live model.
- log investigator: Only error and fatal records are grouped. Warnings and slow requests are not analysed as errors.
- metrics investigator: No Prometheus is connected to this project. Connect it on the Integrations page to compare metrics with the incident time.
- deployment investigator: No CI/CD source is connected to this project. Connect GitHub Actions, GitLab CI, Azure Pipelines or Jenkins on the Integrations page.
- code investigator: Line ranges of suspect symbols are taken at the head commit. Later commits can shift lines, so a change detected in an older commit is approximate.
- test runner: Python packages come only from the sandbox's offline package set (docs/sandbox.md); the sandbox has no network.
- analyst critic: Some or all evidence is DEMO DATA from the demo fixtures, not live evidence.
