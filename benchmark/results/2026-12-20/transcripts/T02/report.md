# Incident report: Duplicate orders and unhandled rejections (BENCHMARK DATA)

> **DEMO DATA.** This report is built from demo fixtures, not live evidence.

- Severity: Critical
- Start: 2026-11-11T17:05:00+00:00
- Generated: 2026-12-20T17:43:15.830790Z by HauntOps from stored records. No model wrote this report.

## Summary

Leading hypothesis: code change, proposed, investigative score 3.25. Commit c4d9efe02b changed saveOrder, which the failing requests' stack frames pass through. The change may have introduced the error.

The investigative score orders hypotheses by the reliability of supporting minus contradicting evidence. It is not a probability.

## What is known

- Commit c4d9efe02b: Tidy order saving (E3)
- 41 records from orders: "Unhandled promise rejection: Error: duplicate key value violates unique constraint <str> at PgOrderRepository.insert (/…" (E1)
- Stack frame maps to saveOrder (src/orders.ts:3) (E4)
- 0 matching error record(s) from orders in the 24 hours before commit c4d9efe02b (E7)

## What remains unknown

- A test run that shows the failure at the commit and its absence before it.
- No affected service was specified on the incident.
- Metrics (error rate, latency, saturation) for the affected services.
- Deployment records (CI/CD) for the day before the incident.
- Deployment records are not connected, so it is unknown which of these commits were running at the incident.
- A test result that reproduces the failure.

## Timeline

- 2026-11-11T10:00:00Z: Commit 9744690653: Add receipt lines (E6)
- 2026-11-11T16:30:00Z: Commit c4d9efe02b: Tidy order saving (E3)
- 2026-11-11T17:00:00Z: Log records mention a deployment or release (E2)
- 2026-11-11T17:02:17Z: First error of group: 41 records from orders: "Unhandled promise rejection: Error: duplicate key value violates unique constraint <str> at PgOrderRepository.insert (/…" (E1)
- 2026-11-11T17:05:00Z: Incident start (as reported)

## Hypotheses

1. **Code change** (Proposed, score 3.25): Commit c4d9efe02b changed saveOrder, which the failing requests' stack frames pass through. The change may have introduced the error.
   - Supporting: E3, E4, E1, E7. Contradicting: none.
   - Supporting: 0.90 (Commit) + 0.85 (Analyzer) + 0.90 (Log) + 0.60 (Log). Contradicting: 0. Score = 3.25.
2. **Release** (Proposed, score 1.40): A deployment or release shortly before the errors changed something besides application code (configuration, dependency versions or infrastructure).
   - Supporting: E2, E1. Contradicting: none.
   - Supporting: 0.50 (Log) + 0.90 (Log). Contradicting: 0. Score = 1.40.
3. **Other change** (Challenged, score 0.05): Commit 9744690653 ("Add receipt lines") landed in the window before the incident and may have caused it.
   - Supporting: E6. Contradicting: E4.
   - Supporting: 0.90 (Commit). Contradicting: 0.85 (Analyzer). Score = 0.05.
4. **Outside the repository** (Rejected, score -0.85): The errors originate outside this repository: in a dependency, the runtime, the database or another service.
   - Supporting: none. Contradicting: E4.
   - Supporting: 0. Contradicting: 0.85 (Analyzer). Score = -0.85.

## Test runs

- suspect c4d9efe02b: jest Error
- parent 9744690653: jest Error

## Next steps

- Review the diff of c4d9efe02b for saveOrder.
- Revert or patch the change in a staging environment and confirm the error stops.
- Add a test that reproduces the failing input if none exists.

## Evidence

| Ref | Type | Title | Source | Reliability | Origin |
|---|---|---|---|---|---|
| E1 | Log | 41 records from orders: "Unhandled promise rejection: Error: duplicate key value violates unique constraint <str> at PgOrderRepository.insert (/…" | log_records/ca6926c0-d761-4f4a-8168-7894add6f6c4 | 0.90 | Demo |
| E2 | Log | Records mentioning a deployment or release (1) | log_records/54c50407-b74c-4973-abb9-f3e3246af95c | 0.50 | Demo |
| E3 | Commit | Commit c4d9efe02b: Tidy order saving | local:t02@c4d9efe02bad73376de67f53e4e9c12c29e7b6cf | 0.90 | Demo |
| E4 | Analyzer | Stack frame maps to saveOrder (src/orders.ts:3) | local:t02@c4d9efe02bad73376de67f53e4e9c12c29e7b6cf:src/orders.ts#L3-L6 | 0.85 | Demo |
| E5 | SourceFile | Source of saveOrder at c4d9efe02b | local:t02@c4d9efe02bad73376de67f53e4e9c12c29e7b6cf:src/orders.ts#L3-L6 | 0.95 | Demo |
| E6 | Commit | Commit 9744690653: Add receipt lines | local:t02@97446906530b164b9488298cb2ac7a0627a2abaa | 0.90 | Demo |
| E7 | Log | 0 matching error record(s) from orders in the 24 hours before commit c4d9efe02b |  | 0.60 | Demo |

## Limitations

- triage: No recorded model run matches this triage input (request key dc9f2bbc167d). Replay mode never calls a model, so no model output is available. Record a run in live mode or configure a live model.
- log investigator: Only error and fatal records are grouped. Warnings and slow requests are not analysed as errors.
- metrics investigator: No Prometheus is connected to this project. Connect it on the Integrations page to compare metrics with the incident time.
- deployment investigator: No CI/CD source is connected to this project. Connect GitHub Actions, GitLab CI, Azure Pipelines or Jenkins on the Integrations page.
- code investigator: Line ranges of suspect symbols are taken at the head commit. Later commits can shift lines, so a change detected in an older commit is approximate.
- test runner: Node packages come only from the sandbox's offline npm cache (docs/sandbox.md); the sandbox has no network.
- test runner: The repository's Node packages could not be installed offline (not in the offline npm cache: @types/jest). The tests ran with the sandbox's own test tools only, so tests that import other packages fail.
- test runner: A Jest test suite failed to run; see the output tail.
- test runner: The test tool reported that no tests ran.
- test runner: The test tool exited with code 1 without printing a result summary; see the output tail.
- analyst critic: Some or all evidence is DEMO DATA from the demo fixtures, not live evidence.
