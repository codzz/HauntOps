# Incident report: Loyalty points are missing at checkout (BENCHMARK DATA)

> **DEMO DATA.** This report is built from demo fixtures, not live evidence.

- Severity: Medium
- Start: 2026-12-22T14:20:00+00:00
- Generated: 2026-12-29T14:52:25.388639Z by HauntOps from stored records. No model wrote this report.

## Summary

Leading hypothesis: code change, proposed, investigative score 3.25. Commit 434ecb5348 changed loyalty.points.points_for, which the failing requests' stack frames pass through. The change may have introduced the error.

The investigative score orders hypotheses by the reliability of supporting minus contradicting evidence. It is not a probability.

## What is known

- Commit 434ecb5348: Share one HTTP client (E5)
- 280 records from loyalty: "Reading points failed Traceback (most recent call last): File <str>, line <n>, in points_for raise LoyaltyError( loyalt…" (E1)
- Stack frame maps to loyalty.points.points_for (loyalty/points.py:8) (E6)
- 0 matching error record(s) from loyalty in the 24 hours before commit 434ecb5348 (E9)

## What remains unknown

- A test run that shows the failure at the commit and its absence before it.
- No affected service was specified on the incident.
- The incident description is very short.
- Metrics (error rate, latency, saturation) for the affected services.
- Deployment records (CI/CD) for the day before the incident.
- Deployment records are not connected, so it is unknown which of these commits were running at the incident.

## Timeline

- 2026-12-22T12:40:00Z: Commit 434ecb5348: Share one HTTP client (E5)
- 2026-12-22T13:25:00Z: Commit ef45de5140: Add a silver badge (E4)
- 2026-12-22T13:55:00Z: Log records mention a deployment or release (E2)
- 2026-12-22T14:19:01Z: First error of group: 280 records from loyalty: "Reading points failed Traceback (most recent call last): File <str>, line <n>, in points_for raise LoyaltyError( loyalt…" (E1)
- 2026-12-22T14:19:01Z: First error of group: 280 records from loyalty: "GET /points/{customer} <n> <n>ms" (E3)
- 2026-12-22T14:20:00Z: Incident start (as reported)

## Hypotheses

1. **Code change** (Proposed, score 3.25): Commit 434ecb5348 changed loyalty.points.points_for, which the failing requests' stack frames pass through. The change may have introduced the error.
   - Supporting: E5, E6, E1, E9. Contradicting: none.
   - Supporting: 0.90 (Commit) + 0.85 (Analyzer) + 0.90 (Log) + 0.60 (Log). Contradicting: 0. Score = 3.25.
2. **Release** (Proposed, score 1.40): A deployment or release shortly before the errors changed something besides application code (configuration, dependency versions or infrastructure).
   - Supporting: E2, E1. Contradicting: none.
   - Supporting: 0.50 (Log) + 0.90 (Log). Contradicting: 0. Score = 1.40.
3. **Outside the repository** (Challenged, score 0.95): The errors originate outside this repository: another system refused access. The log says: "loyalty.points.LoyaltyError: loyalty service answered 401 Unauthorized".
   - Supporting: E1, E3. Contradicting: E6.
   - Supporting: 0.90 (Log) + 0.90 (Log). Contradicting: 0.85 (Analyzer). Score = 0.95.
4. **Other change** (Challenged, score 0.05): Commit ef45de5140 ("Add a silver badge") landed in the window before the incident and may have caused it.
   - Supporting: E4. Contradicting: E6.
   - Supporting: 0.90 (Commit). Contradicting: 0.85 (Analyzer). Score = 0.05.

## Test runs

- suspect 434ecb5348: pytest Passed (2 passed, 0 failed)
- parent 1fad4ffbe9: pytest Passed (2 passed, 0 failed)

## Next steps

- Review the diff of 434ecb5348 for loyalty.points.points_for.
- Revert or patch the change in a staging environment and confirm the error stops.
- Add a test that reproduces the failing input if none exists.

## Evidence

| Ref | Type | Title | Source | Reliability | Origin |
|---|---|---|---|---|---|
| E1 | Log | 280 records from loyalty: "Reading points failed Traceback (most recent call last): File <str>, line <n>, in points_for raise LoyaltyError( loyalt…" | log_records/268bc492-a6df-43e2-be5b-46d39ecef921 | 0.90 | Demo |
| E2 | Log | Records mentioning a deployment or release (1) | log_records/e0e599dc-336d-423d-9b94-bf0e72a61062 | 0.50 | Demo |
| E3 | Log | 280 records from loyalty: "GET /points/{customer} <n> <n>ms" | log_records/16270a3d-bdb3-45bb-870f-c542cadafc4f | 0.90 | Demo |
| E4 | Commit | Commit ef45de5140: Add a silver badge | local:m01@ef45de51404d357fa6f29b2bdca21c5dc7b546fd | 0.90 | Demo |
| E5 | Commit | Commit 434ecb5348: Share one HTTP client | local:m01@434ecb5348d36485177e9e0c04f8f5cb4b273251 | 0.90 | Demo |
| E6 | Analyzer | Stack frame maps to loyalty.points.points_for (loyalty/points.py:8) | local:m01@ef45de51404d357fa6f29b2bdca21c5dc7b546fd:loyalty/points.py#L8-L12 | 0.85 | Demo |
| E7 | SourceFile | Source of loyalty.points.points_for at ef45de5140 | local:m01@ef45de51404d357fa6f29b2bdca21c5dc7b546fd:loyalty/points.py#L8-L12 | 0.95 | Demo |
| E8 | Reproduction | Tests pass at 434ecb5348 and at its parent | test_runs/8a79d208-59c9-4aa8-9e0b-8f72a46c8644 | 0.70 | Demo |
| E9 | Log | 0 matching error record(s) from loyalty in the 24 hours before commit 434ecb5348 |  | 0.60 | Demo |

## Limitations

- triage: No recorded model run matches this triage input (request key ccaa1dedde53). Replay mode never calls a model, so no model output is available. Record a run in live mode or configure a live model.
- log investigator: Only error and fatal records are grouped. Warnings and slow requests are not analysed as errors.
- metrics investigator: No Prometheus is connected to this project. Connect it on the Integrations page to compare metrics with the incident time.
- deployment investigator: No CI/CD source is connected to this project. Connect GitHub Actions, GitLab CI, Azure Pipelines or Jenkins on the Integrations page.
- code investigator: Line ranges of suspect symbols are taken at the head commit. Later commits can shift lines, so a change detected in an older commit is approximate.
- test runner: Python packages come only from the sandbox's offline package set (docs/sandbox.md); the sandbox has no network.
- analyst critic: Some or all evidence is DEMO DATA from the demo fixtures, not live evidence.
