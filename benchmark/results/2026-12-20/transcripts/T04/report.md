# Incident report: Checkout fails for every customer (BENCHMARK DATA)

> **DEMO DATA.** This report is built from demo fixtures, not live evidence.

- Severity: Critical
- Start: 2026-11-22T14:30:00+00:00
- Generated: 2026-12-20T17:43:16.005260Z by HauntOps from stored records. No model wrote this report.

## Summary

Leading hypothesis: release, proposed, investigative score 1.40. A deployment or release shortly before the errors changed something besides application code (configuration, dependency versions or infrastructure).

The investigative score orders hypotheses by the reliability of supporting minus contradicting evidence. It is not a probability.

## What is known

- 372 records from checkout-web: "Error: Not implemented at startNewCheckout (/srv/app/src/checkout.ts:<n>:<n>) at startCheckout (/srv/app/src/checkout.t…" (E1)
- Records mentioning a deployment or release (1) (E2)

## What remains unknown

- Deployment records listing what the release contained.
- No affected service was specified on the incident.
- Metrics (error rate, latency, saturation) for the affected services.
- Deployment records (CI/CD) for the day before the incident.
- Deployment records are not connected, so it is unknown which of these commits were running at the incident.
- A test result that reproduces the failure.

## Timeline

- 2026-11-21T11:00:00Z: Commit 3b2879df78: Free express shipping over 50 (E7)
- 2026-11-22T14:00:00Z: Commit a9278eb61b: Enable new checkout for everyone (E6)
- 2026-11-22T14:26:00Z: Log records mention a deployment or release (E2)
- 2026-11-22T14:28:03Z: First error of group: 372 records from checkout-web: "Error: Not implemented at startNewCheckout (/srv/app/src/checkout.ts:<n>:<n>) at startCheckout (/srv/app/src/checkout.t…" (E1)
- 2026-11-22T14:28:03Z: First error of group: 372 records from checkout-web: "POST /checkout/start <n> <n>ms" (E3)
- 2026-11-22T14:30:00Z: Incident start (as reported)

## Hypotheses

1. **Release** (Proposed, score 1.40): A deployment or release shortly before the errors changed something besides application code (configuration, dependency versions or infrastructure).
   - Supporting: E2, E1. Contradicting: none.
   - Supporting: 0.50 (Log) + 0.90 (Log). Contradicting: 0. Score = 1.40.
2. **Other change** (Rejected, score -0.80): Commit a9278eb61b ("Enable new checkout for everyone") landed in the window before the incident and may have caused it.
   - Supporting: E6. Contradicting: E4, E8.
   - Supporting: 0.90 (Commit). Contradicting: 0.85 (Analyzer) + 0.85 (Analyzer). Score = -0.80.
3. **Other change** (Rejected, score -0.80): Commit 3b2879df78 ("Free express shipping over 50") landed in the window before the incident and may have caused it.
   - Supporting: E7. Contradicting: E4, E8.
   - Supporting: 0.90 (Commit). Contradicting: 0.85 (Analyzer) + 0.85 (Analyzer). Score = -0.80.
4. **Outside the repository** (Rejected, score -0.80): The errors originate outside this repository: in a dependency, the runtime, the database or another service.
   - Supporting: E3. Contradicting: E4, E8.
   - Supporting: 0.90 (Log). Contradicting: 0.85 (Analyzer) + 0.85 (Analyzer). Score = -0.80.

## Next steps

- Compare configuration and dependency versions between the previous and the current release.
- Connect deployment records (CI/CD) so release contents can be checked.

## Evidence

| Ref | Type | Title | Source | Reliability | Origin |
|---|---|---|---|---|---|
| E1 | Log | 372 records from checkout-web: "Error: Not implemented at startNewCheckout (/srv/app/src/checkout.ts:<n>:<n>) at startCheckout (/srv/app/src/checkout.t…" | log_records/c4bb601d-c039-45b1-a950-529bbe637ecd | 0.90 | Demo |
| E2 | Log | Records mentioning a deployment or release (1) | log_records/65fec1e7-a537-4d9c-9a3f-53dc2d87c531 | 0.50 | Demo |
| E3 | Log | 372 records from checkout-web: "POST /checkout/start <n> <n>ms" | log_records/d831f05d-8548-4218-af7a-f3a3c95e33d3 | 0.90 | Demo |
| E4 | Analyzer | Stack frame maps to startNewCheckout (src/checkout.ts:7) | local:t04@a9278eb61b7300d333daa3aa964530e968a0def9:src/checkout.ts#L7-L9 | 0.85 | Demo |
| E5 | SourceFile | Source of startNewCheckout at a9278eb61b | local:t04@a9278eb61b7300d333daa3aa964530e968a0def9:src/checkout.ts#L7-L9 | 0.95 | Demo |
| E6 | Commit | Commit a9278eb61b: Enable new checkout for everyone | local:t04@a9278eb61b7300d333daa3aa964530e968a0def9 | 0.90 | Demo |
| E7 | Commit | Commit 3b2879df78: Free express shipping over 50 | local:t04@3b2879df78f2a90b699bd3cf0a4d1bff31e84d76 | 0.90 | Demo |
| E8 | Analyzer | Stack frame maps to startCheckout (src/checkout.ts:11) | local:t04@a9278eb61b7300d333daa3aa964530e968a0def9:src/checkout.ts#L11-L13 | 0.85 | Demo |
| E9 | SourceFile | Source of startCheckout at a9278eb61b | local:t04@a9278eb61b7300d333daa3aa964530e968a0def9:src/checkout.ts#L11-L13 | 0.95 | Demo |

## Limitations

- triage: No recorded model run matches this triage input (request key 05bdf900d5f3). Replay mode never calls a model, so no model output is available. Record a run in live mode or configure a live model.
- log investigator: Only error and fatal records are grouped. Warnings and slow requests are not analysed as errors.
- metrics investigator: No Prometheus is connected to this project. Connect it on the Integrations page to compare metrics with the incident time.
- deployment investigator: No CI/CD source is connected to this project. Connect GitHub Actions, GitLab CI, Azure Pipelines or Jenkins on the Integrations page.
- code investigator: Line ranges of suspect symbols are taken at the head commit. Later commits can shift lines, so a change detected in an older commit is approximate.
- test runner: The code investigator found no commit in the window that changed a symbol named by the stack frames.
- analyst critic: Some or all evidence is DEMO DATA from the demo fixtures, not live evidence.
- analyst critic: Tests were not run: No tests were run: there is no suspect commit to test.
