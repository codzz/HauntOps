# Incident report: Order history fails on the last page (BENCHMARK DATA)

> **DEMO DATA.** This report is built from demo fixtures, not live evidence.

- Severity: Medium
- Start: 2026-11-09T10:40:00+00:00
- Generated: 2026-12-27T17:47:16.108106Z by HauntOps from stored records. No model wrote this report.

## Summary

Leading hypothesis: code change, supported, investigative score 3.50. Commit 196997475a changed Orders.History.OrderHistory.Page, which the failing requests' stack frames pass through. The change may have introduced the error.

The investigative score orders hypotheses by the reliability of supporting minus contradicting evidence. It is not a probability.

## What is known

- Tests fail at 196997475a and pass at its parent (E8)
- Commit 196997475a: Simplify paging maths (E5)
- 39 records from orders: "Unhandled exception while handling GET /api/orders/history: System.ArgumentOutOfRangeException: Index was out of range.…" (E1)
- Stack frame maps to Orders.History.OrderHistory.Page (src/Orders/History/OrderHistory.cs:7) (E6)

## What remains unknown

- Logs from orders before the commit, to check whether the error already occurred.
- No affected service was specified on the incident.
- Metrics (error rate, latency, saturation) for the affected services.
- Deployment records (CI/CD) for the day before the incident.
- Deployment records are not connected, so it is unknown which of these commits were running at the incident.

## Timeline

- 2026-11-08T16:05:00Z: Commit 196997475a: Simplify paging maths (E5)
- 2026-11-09T09:50:00Z: Commit f73bb2935c: Add order export to CSV (E4)
- 2026-11-09T10:31:00Z: Log records mention a deployment or release (E2)
- 2026-11-09T10:35:18Z: First error of group: 39 records from orders: "Unhandled exception while handling GET /api/orders/history: System.ArgumentOutOfRangeException: Index was out of range.…" (E1)
- 2026-11-09T10:35:18Z: First error of group: 39 records from orders: "GET /api/orders/history <n> <n>ms" (E3)
- 2026-11-09T10:40:00Z: Incident start (as reported)

## Hypotheses

1. **Code change** (Supported, score 3.50): Commit 196997475a changed Orders.History.OrderHistory.Page, which the failing requests' stack frames pass through. The change may have introduced the error.
   - Supporting: E5, E6, E1, E8. Contradicting: none.
   - Supporting: 0.90 (Commit) + 0.75 (Analyzer) + 0.90 (Log) + 0.95 (Reproduction). Contradicting: 0. Score = 3.50.
2. **Release** (Challenged, score 0.45): A deployment or release shortly before the errors changed something besides application code (configuration, dependency versions or infrastructure).
   - Supporting: E2, E1. Contradicting: E8.
   - Supporting: 0.50 (Log) + 0.90 (Log). Contradicting: 0.95 (Reproduction). Score = 0.45.
3. **Other change** (Challenged, score 0.15): Commit f73bb2935c ("Add order export to CSV") landed in the window before the incident and may have caused it.
   - Supporting: E4. Contradicting: E6.
   - Supporting: 0.90 (Commit). Contradicting: 0.75 (Analyzer). Score = 0.15.
4. **Outside the repository** (Challenged, score 0.15): The errors originate outside this repository: in a dependency, the runtime, the database or another service.
   - Supporting: E3. Contradicting: E6.
   - Supporting: 0.90 (Log). Contradicting: 0.75 (Analyzer). Score = 0.15.

## Test runs

- suspect 196997475a: dotnet-test Failed (1 passed, 1 failed)
- parent 8dd770b362: dotnet-test Passed (2 passed, 0 failed)

## Next steps

- Review the diff of 196997475a for Orders.History.OrderHistory.Page.
- Revert or patch the change in a staging environment and confirm the error stops.
- Add a test that reproduces the failing input if none exists.

## Evidence

| Ref | Type | Title | Source | Reliability | Origin |
|---|---|---|---|---|---|
| E1 | Log | 39 records from orders: "Unhandled exception while handling GET /api/orders/history: System.ArgumentOutOfRangeException: Index was out of range.…" | log_records/b0520274-a6ad-4bcf-aa6d-4fa32d57860c | 0.90 | Demo |
| E2 | Log | Records mentioning a deployment or release (1) | log_records/17cc12bc-250d-497f-b5d9-9dac8becc06f | 0.50 | Demo |
| E3 | Log | 39 records from orders: "GET /api/orders/history <n> <n>ms" | log_records/90e7e2f9-9fa1-43b8-bc36-52851f0a459c | 0.90 | Demo |
| E4 | Commit | Commit f73bb2935c: Add order export to CSV | local:b02@f73bb2935c4718768915b8d522622252d3c6cc71 | 0.90 | Demo |
| E5 | Commit | Commit 196997475a: Simplify paging maths | local:b02@196997475aafd699f30454fd8b4c9cf65760c01a | 0.90 | Demo |
| E6 | Analyzer | Stack frame maps to Orders.History.OrderHistory.Page (src/Orders/History/OrderHistory.cs:7) | local:b02@f73bb2935c4718768915b8d522622252d3c6cc71:src/Orders/History/OrderHistory.cs#L7-L16 | 0.75 | Demo |
| E7 | SourceFile | Source of Orders.History.OrderHistory.Page at f73bb2935c | local:b02@f73bb2935c4718768915b8d522622252d3c6cc71:src/Orders/History/OrderHistory.cs#L7-L16 | 0.95 | Demo |
| E8 | Reproduction | Tests fail at 196997475a and pass at its parent | test_runs/5986bab5-6ef2-471f-86e1-7eccda722770 | 0.95 | Demo |

## Limitations

- triage: No recorded model run matches this triage input (request key c9b4acfe8def). Replay mode never calls a model, so no model output is available. Record a run in live mode or configure a live model.
- log investigator: Only error and fatal records are grouped. Warnings and slow requests are not analysed as errors.
- metrics investigator: No Prometheus is connected to this project. Connect it on the Integrations page to compare metrics with the incident time.
- deployment investigator: No CI/CD source is connected to this project. Connect GitHub Actions, GitLab CI, Azure Pipelines or Jenkins on the Integrations page.
- code investigator: Line ranges of suspect symbols are taken at the head commit. Later commits can shift lines, so a change detected in an older commit is approximate.
- test runner: Only packages pre-restored in the sandbox image are available; the sandbox has no network.
- analyst critic: Some or all evidence is DEMO DATA from the demo fixtures, not live evidence.
