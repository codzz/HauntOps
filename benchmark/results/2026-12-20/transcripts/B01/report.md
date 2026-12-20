# Incident report: Checkout returns HTTP 500 for some orders (BENCHMARK DATA)

> **DEMO DATA.** This report is built from demo fixtures, not live evidence.

- Severity: High
- Start: 2026-11-04T14:02:00+00:00
- Generated: 2026-12-20T17:42:14.285795Z by HauntOps from stored records. No model wrote this report.

## Summary

Leading hypothesis: code change, supported, investigative score 4.10. Commit d2d3499e9f changed Checkout.Pricing.PriceCalculator.Total, which the failing requests' stack frames pass through. The change may have introduced the error.

The investigative score orders hypotheses by the reliability of supporting minus contradicting evidence. It is not a probability.

## What is known

- Tests fail at d2d3499e9f and pass at its parent (E10)
- Commit d2d3499e9f: Allow orders without a currency (E7)
- 35 records from checkout: "Unhandled exception while handling POST /api/checkout: System.NullReferenceException: Object reference not set to an in…" (E4)
- Stack frame maps to Checkout.Pricing.PriceCalculator.Total (src/Checkout/Pricing/PriceCalculator.cs:5) (E5)
- 0 matching error record(s) from checkout in the 24 hours before commit d2d3499e9f (E11)

## What remains unknown

- No affected service was specified on the incident.
- Metrics (error rate, latency, saturation) for the affected services.
- Deployment records (CI/CD) for the day before the incident.
- Deployment records are not connected, so it is unknown which of these commits were running at the incident.

## Timeline

- 2026-11-03T10:15:00Z: Commit e0d10f25c3: Add a line count to the checkout summary (E8)
- 2026-11-04T12:38:13Z: First error of group: 5 records from payments: "POST /api/payments <n> <n>ms" (E3)
- 2026-11-04T13:20:00Z: Commit d2d3499e9f: Allow orders without a currency (E7)
- 2026-11-04T13:45:00Z: Commit a16d42b83b: Document the payment hand-off (E9)
- 2026-11-04T13:56:00Z: Log records mention a deployment or release (E2)
- 2026-11-04T14:00:24Z: First error of group: 35 records from checkout: "POST /api/checkout <n> <n>ms" (E1)
- 2026-11-04T14:00:24Z: First error of group: 35 records from checkout: "Unhandled exception while handling POST /api/checkout: System.NullReferenceException: Object reference not set to an in…" (E4)
- 2026-11-04T14:02:00Z: Incident start (as reported)

## Hypotheses

1. **Code change** (Supported, score 4.10): Commit d2d3499e9f changed Checkout.Pricing.PriceCalculator.Total, which the failing requests' stack frames pass through. The change may have introduced the error.
   - Supporting: E7, E5, E4, E10, E11. Contradicting: none.
   - Supporting: 0.90 (Commit) + 0.75 (Analyzer) + 0.90 (Log) + 0.95 (Reproduction) + 0.60 (Log). Contradicting: 0. Score = 4.10.
2. **Outside the repository** (Challenged, score 1.05): The errors originate outside this repository: in a dependency, the runtime, the database or another service.
   - Supporting: E1, E3. Contradicting: E5.
   - Supporting: 0.90 (Log) + 0.90 (Log). Contradicting: 0.75 (Analyzer). Score = 1.05.
3. **Release** (Challenged, score 0.45): A deployment or release shortly before the errors changed something besides application code (configuration, dependency versions or infrastructure).
   - Supporting: E2, E1. Contradicting: E10.
   - Supporting: 0.50 (Log) + 0.90 (Log). Contradicting: 0.95 (Reproduction). Score = 0.45.
4. **Other change** (Challenged, score 0.15): Commit a16d42b83b ("Document the payment hand-off") landed in the window before the incident and may have caused it.
   - Supporting: E9. Contradicting: E5.
   - Supporting: 0.90 (Commit). Contradicting: 0.75 (Analyzer). Score = 0.15.
5. **Other change** (Challenged, score 0.15): Commit e0d10f25c3 ("Add a line count to the checkout summary") landed in the window before the incident and may have caused it.
   - Supporting: E8. Contradicting: E5.
   - Supporting: 0.90 (Commit). Contradicting: 0.75 (Analyzer). Score = 0.15.

## Test runs

- suspect d2d3499e9f: dotnet-test Failed (1 passed, 1 failed)
- parent e0d10f25c3: dotnet-test Passed (2 passed, 0 failed)

## Next steps

- Review the diff of d2d3499e9f for Checkout.Pricing.PriceCalculator.Total.
- Revert or patch the change in a staging environment and confirm the error stops.
- Add a test that reproduces the failing input if none exists.

## Evidence

| Ref | Type | Title | Source | Reliability | Origin |
|---|---|---|---|---|---|
| E1 | Log | 35 records from checkout: "POST /api/checkout <n> <n>ms" | log_records/25e45312-6535-467d-93e4-0590bfa56c33 | 0.90 | Demo |
| E2 | Log | Records mentioning a deployment or release (2) | log_records/9e8bcc16-48fb-4d29-aaf1-cc1a0882b828 | 0.50 | Demo |
| E3 | Log | 5 records from payments: "POST /api/payments <n> <n>ms" | log_records/e58f4bd5-9352-4576-b925-cd00a430e4ba | 0.90 | Demo |
| E4 | Log | 35 records from checkout: "Unhandled exception while handling POST /api/checkout: System.NullReferenceException: Object reference not set to an in…" | log_records/6bd39627-1f52-4056-a3e2-e0d3161561c6 | 0.90 | Demo |
| E5 | Analyzer | Stack frame maps to Checkout.Pricing.PriceCalculator.Total (src/Checkout/Pricing/PriceCalculator.cs:5) | local:b01@a16d42b83b634219005b30164313830f9c3310b1:src/Checkout/Pricing/PriceCalculator.cs#L5-L10 | 0.75 | Demo |
| E6 | SourceFile | Source of Checkout.Pricing.PriceCalculator.Total at a16d42b83b | local:b01@a16d42b83b634219005b30164313830f9c3310b1:src/Checkout/Pricing/PriceCalculator.cs#L5-L10 | 0.95 | Demo |
| E7 | Commit | Commit d2d3499e9f: Allow orders without a currency | local:b01@d2d3499e9f3dc5a814f93264ab1727a33f495360 | 0.90 | Demo |
| E8 | Commit | Commit e0d10f25c3: Add a line count to the checkout summary | local:b01@e0d10f25c3b38b4923c056a5fc43a557ec087f6c | 0.90 | Demo |
| E9 | Commit | Commit a16d42b83b: Document the payment hand-off | local:b01@a16d42b83b634219005b30164313830f9c3310b1 | 0.90 | Demo |
| E10 | Reproduction | Tests fail at d2d3499e9f and pass at its parent | test_runs/3fa73596-455e-45dd-aca4-7d62e6c9f462 | 0.95 | Demo |
| E11 | Log | 0 matching error record(s) from checkout in the 24 hours before commit d2d3499e9f |  | 0.60 | Demo |

## Limitations

- triage: No recorded model run matches this triage input (request key bec5518fb5dd). Replay mode never calls a model, so no model output is available. Record a run in live mode or configure a live model.
- log investigator: Only error and fatal records are grouped. Warnings and slow requests are not analysed as errors.
- metrics investigator: No Prometheus is connected to this project. Connect it on the Integrations page to compare metrics with the incident time.
- deployment investigator: No CI/CD source is connected to this project. Connect GitHub Actions, GitLab CI, Azure Pipelines or Jenkins on the Integrations page.
- code investigator: Line ranges of suspect symbols are taken at the head commit. Later commits can shift lines, so a change detected in an older commit is approximate.
- test runner: Only packages pre-restored in the sandbox image are available; the sandbox has no network.
- analyst critic: Some or all evidence is DEMO DATA from the demo fixtures, not live evidence.
