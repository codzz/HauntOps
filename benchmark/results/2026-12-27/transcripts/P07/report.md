# Incident report: Every card payment fails (BENCHMARK DATA)

> **DEMO DATA.** This report is built from demo fixtures, not live evidence.

- Severity: Critical
- Start: 2026-11-21T16:45:00+00:00
- Generated: 2026-12-27T17:48:00.636431Z by HauntOps from stored records. No model wrote this report.

## Summary

Leading hypothesis: release, proposed, investigative score 1.40. A deployment or release shortly before the errors changed something besides application code (configuration, dependency versions or infrastructure).

The investigative score orders hypotheses by the reliability of supporting minus contradicting evidence. It is not a probability.

## What is known

- 230 records from payments: "Charge failed Traceback (most recent call last): File <str>, line <n>, in charge raise ProviderError(f<str>) payments.p…" (E1)
- Records mentioning a deployment or release (1) (E3)

## What remains unknown

- Deployment records listing what the release contained.
- No affected service was specified on the incident.
- The incident description is very short.
- Metrics (error rate, latency, saturation) for the affected services.
- Deployment records (CI/CD) for the day before the incident.
- Deployment records are not connected, so it is unknown which of these commits were running at the incident.
- A test result that reproduces the failure.

## Timeline

- 2026-11-21T16:35:00Z: Commit 8a9562c3dc: Document retry behaviour (E6)
- 2026-11-21T16:40:00Z: Log records mention a deployment or release (E3)
- 2026-11-21T16:44:16Z: First error of group: 230 records from payments: "Charge failed Traceback (most recent call last): File <str>, line <n>, in charge raise ProviderError(f<str>) payments.p…" (E1)
- 2026-11-21T16:44:16Z: First error of group: 230 records from payments: "POST /payments <n> <n>ms" (E2)
- 2026-11-21T16:45:00Z: Incident start (as reported)

## Hypotheses

1. **Release** (Proposed, score 1.40): A deployment or release shortly before the errors changed something besides application code (configuration, dependency versions or infrastructure).
   - Supporting: E3, E1. Contradicting: none.
   - Supporting: 0.50 (Log) + 0.90 (Log). Contradicting: 0. Score = 1.40.
2. **Outside the repository** (Challenged, score 0.95): The errors originate outside this repository: another system answered with an error response. The log says: "payments.payclient.ProviderError: payments provider returned HTTP 503".
   - Supporting: E1, E2. Contradicting: E5.
   - Supporting: 0.90 (Log) + 0.90 (Log). Contradicting: 0.85 (Analyzer). Score = 0.95.
3. **Other change** (Challenged, score 0.05): Commit 8a9562c3dc ("Document retry behaviour") landed in the window before the incident and may have caused it.
   - Supporting: E6. Contradicting: E5.
   - Supporting: 0.90 (Commit). Contradicting: 0.85 (Analyzer). Score = 0.05.

## Next steps

- Compare configuration and dependency versions between the previous and the current release.
- Connect deployment records (CI/CD) so release contents can be checked.

## Evidence

| Ref | Type | Title | Source | Reliability | Origin |
|---|---|---|---|---|---|
| E1 | Log | 230 records from payments: "Charge failed Traceback (most recent call last): File <str>, line <n>, in charge raise ProviderError(f<str>) payments.p…" | log_records/1836ddd2-05e1-40a1-9602-7a6163d97254 | 0.90 | Demo |
| E2 | Log | 230 records from payments: "POST /payments <n> <n>ms" | log_records/7ee7103b-3ebf-4688-8375-ae19f8259db6 | 0.90 | Demo |
| E3 | Log | Records mentioning a deployment or release (1) | log_records/a045c6af-c984-4bdd-92a3-57ed9ef56619 | 0.50 | Demo |
| E4 | SourceFile | Source of payments.payclient.charge at 8a9562c3dc | local:p07@8a9562c3dc3950c6db3a7058b72514e8b282d463:payments/payclient.py#L8-L13 | 0.95 | Demo |
| E5 | Analyzer | Stack frame maps to payments.payclient.charge (payments/payclient.py:8) | local:p07@8a9562c3dc3950c6db3a7058b72514e8b282d463:payments/payclient.py#L8-L13 | 0.85 | Demo |
| E6 | Commit | Commit 8a9562c3dc: Document retry behaviour | local:p07@8a9562c3dc3950c6db3a7058b72514e8b282d463 | 0.90 | Demo |

## Limitations

- triage: No recorded model run matches this triage input (request key c81c5600b462). Replay mode never calls a model, so no model output is available. Record a run in live mode or configure a live model.
- log investigator: Only error and fatal records are grouped. Warnings and slow requests are not analysed as errors.
- metrics investigator: No Prometheus is connected to this project. Connect it on the Integrations page to compare metrics with the incident time.
- deployment investigator: No CI/CD source is connected to this project. Connect GitHub Actions, GitLab CI, Azure Pipelines or Jenkins on the Integrations page.
- code investigator: Line ranges of suspect symbols are taken at the head commit. Later commits can shift lines, so a change detected in an older commit is approximate.
- test runner: The code investigator found no commit in the window that changed a symbol named by the stack frames.
- analyst critic: Some or all evidence is DEMO DATA from the demo fixtures, not live evidence.
- analyst critic: Tests were not run: No tests were run: there is no suspect commit to test.
