# Incident report: Basket page errors for new visitors (BENCHMARK DATA)

> **DEMO DATA.** This report is built from demo fixtures, not live evidence.

- Severity: Medium
- Start: 2026-11-25T15:30:00+00:00
- Generated: 2026-12-20T17:42:53.228363Z by HauntOps from stored records. No model wrote this report.

## Summary

Leading hypothesis: code change, proposed, investigative score 2.55. Commit 3205bafa73 changed Shipping.ShippingQuote.PerItem, which the failing requests' stack frames pass through. The change may have introduced the error.

The investigative score orders hypotheses by the reliability of supporting minus contradicting evidence. It is not a probability.

## What is known

- Commit 3205bafa73: Quote shipping per item (E7)
- 63 records from shipping: "Unhandled exception while handling GET /api/shipping/quote: System.DivideByZeroException: Attempted to divide by zero. …" (E2)
- Stack frame maps to Shipping.ShippingQuote.PerItem (src/Shipping/ShippingQuote.cs:14) (E5)

## What remains unknown

- Logs from shipping before the commit, to check whether the error already occurred.
- A test run that shows the failure at the commit and its absence before it.
- No affected service was specified on the incident.
- Metrics (error rate, latency, saturation) for the affected services.
- Deployment records (CI/CD) for the day before the incident.
- Deployment records are not connected, so it is unknown which of these commits were running at the incident.

## Timeline

- 2026-11-25T11:10:00Z: Commit 3205bafa73: Quote shipping per item (E7)
- 2026-11-25T14:20:00Z: Commit 6a2cf79a69: Rename quote variables (E4)
- 2026-11-25T15:25:00Z: Log records mention a deployment or release (E1)
- 2026-11-25T15:27:07Z: First error of group: 63 records from shipping: "Unhandled exception while handling GET /api/shipping/quote: System.DivideByZeroException: Attempted to divide by zero. …" (E2)
- 2026-11-25T15:27:07Z: First error of group: 63 records from shipping: "GET /api/shipping/quote <n> <n>ms" (E3)
- 2026-11-25T15:30:00Z: Incident start (as reported)

## Hypotheses

1. **Code change** (Proposed, score 2.55): Commit 3205bafa73 changed Shipping.ShippingQuote.PerItem, which the failing requests' stack frames pass through. The change may have introduced the error.
   - Supporting: E7, E5, E2. Contradicting: none.
   - Supporting: 0.90 (Commit) + 0.75 (Analyzer) + 0.90 (Log). Contradicting: 0. Score = 2.55.
2. **Code change** (Challenged, score 1.75): Commit 6a2cf79a69 changed Shipping.ShippingQuote.PerItem, which the failing requests' stack frames pass through. The change may have introduced the error.
   - Supporting: E4, E5, E2. Contradicting: E8.
   - Supporting: 0.90 (Commit) + 0.75 (Analyzer) + 0.90 (Log). Contradicting: 0.80 (Reproduction). Score = 1.75.
3. **Release** (Proposed, score 1.40): A deployment or release shortly before the errors changed something besides application code (configuration, dependency versions or infrastructure).
   - Supporting: E1, E2. Contradicting: none.
   - Supporting: 0.50 (Log) + 0.90 (Log). Contradicting: 0. Score = 1.40.
4. **Outside the repository** (Challenged, score 0.15): The errors originate outside this repository: in a dependency, the runtime, the database or another service.
   - Supporting: E3. Contradicting: E5.
   - Supporting: 0.90 (Log). Contradicting: 0.75 (Analyzer). Score = 0.15.

## Test runs

- suspect 6a2cf79a69: dotnet-test Failed (4 passed, 1 failed)
- parent 3205bafa73: dotnet-test Failed (4 passed, 1 failed)

## Next steps

- Review the diff of 3205bafa73 for Shipping.ShippingQuote.PerItem.
- Revert or patch the change in a staging environment and confirm the error stops.
- Add a test that reproduces the failing input if none exists.

## Evidence

| Ref | Type | Title | Source | Reliability | Origin |
|---|---|---|---|---|---|
| E1 | Log | Records mentioning a deployment or release (1) | log_records/61e54a4b-bf0b-4354-b07a-9fcbad6932fe | 0.50 | Demo |
| E2 | Log | 63 records from shipping: "Unhandled exception while handling GET /api/shipping/quote: System.DivideByZeroException: Attempted to divide by zero. …" | log_records/18b281a0-96d8-4eda-8f26-0a88cd70c8d0 | 0.90 | Demo |
| E3 | Log | 63 records from shipping: "GET /api/shipping/quote <n> <n>ms" | log_records/1da77d48-4660-43f3-9b34-a6e6dd378f76 | 0.90 | Demo |
| E4 | Commit | Commit 6a2cf79a69: Rename quote variables | local:b08@6a2cf79a690f2ba79e2bbae983d8de8fdf65bdd8 | 0.90 | Demo |
| E5 | Analyzer | Stack frame maps to Shipping.ShippingQuote.PerItem (src/Shipping/ShippingQuote.cs:14) | local:b08@6a2cf79a690f2ba79e2bbae983d8de8fdf65bdd8:src/Shipping/ShippingQuote.cs#L14-L19 | 0.75 | Demo |
| E6 | SourceFile | Source of Shipping.ShippingQuote.PerItem at 6a2cf79a69 | local:b08@6a2cf79a690f2ba79e2bbae983d8de8fdf65bdd8:src/Shipping/ShippingQuote.cs#L14-L19 | 0.95 | Demo |
| E7 | Commit | Commit 3205bafa73: Quote shipping per item | local:b08@3205bafa7333e55fd6976d9ba1a0be108d7c6c98 | 0.90 | Demo |
| E8 | Reproduction | Tests fail at 6a2cf79a69 and at its parent | test_runs/3c390680-e857-45da-87b5-80bd6dcde99d | 0.80 | Demo |

## Limitations

- triage: No recorded model run matches this triage input (request key f953eca12554). Replay mode never calls a model, so no model output is available. Record a run in live mode or configure a live model.
- log investigator: Only error and fatal records are grouped. Warnings and slow requests are not analysed as errors.
- metrics investigator: No Prometheus is connected to this project. Connect it on the Integrations page to compare metrics with the incident time.
- deployment investigator: No CI/CD source is connected to this project. Connect GitHub Actions, GitLab CI, Azure Pipelines or Jenkins on the Integrations page.
- code investigator: Line ranges of suspect symbols are taken at the head commit. Later commits can shift lines, so a change detected in an older commit is approximate.
- test runner: Only packages pre-restored in the sandbox image are available; the sandbox has no network.
- analyst critic: Some or all evidence is DEMO DATA from the demo fixtures, not live evidence.
