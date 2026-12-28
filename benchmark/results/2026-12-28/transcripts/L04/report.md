# Incident report: Home page does not load (BENCHMARK DATA)

> **DEMO DATA.** This report is built from demo fixtures, not live evidence.

- Severity: Critical
- Start: 2026-12-13T20:15:00+00:00
- Generated: 2026-12-28T16:21:19.306691Z by HauntOps from stored records. No model wrote this report.

## Summary

Leading hypothesis: code change, proposed, investigative score 3.25. Commit 16c635641e changed recommendationsFor, which the failing requests' stack frames pass through. The change may have introduced the error.

The investigative score orders hypotheses by the reliability of supporting minus contradicting evidence. It is not a probability.

## What is known

- Commit 16c635641e: Retry recommendations (E5)
- 337 records from storefront-web: "Error: recommendations answered <n> Service Unavailable at recommendationsFor (/srv/app/src/recommendations.ts:<n>:<n>)…" (E1)
- Stack frame maps to recommendationsFor (src/recommendations.ts:4) (E4)
- 0 matching error record(s) from storefront-web in the 24 hours before commit 16c635641e (E7)

## What remains unknown

- A test run that shows the failure at the commit and its absence before it.
- No affected service was specified on the incident.
- Metrics (error rate, latency, saturation) for the affected services.
- Deployment records (CI/CD) for the day before the incident.
- Deployment records are not connected, so it is unknown which of these commits were running at the incident.
- A test result that reproduces the failure.

## Timeline

- 2026-12-13T19:10:00Z: Log records mention a deployment or release (E2)
- 2026-12-13T19:40:00Z: Commit 16c635641e: Retry recommendations (E5)
- 2026-12-13T20:13:06Z: First error of group: 337 records from storefront-web: "Error: recommendations answered <n> Service Unavailable at recommendationsFor (/srv/app/src/recommendations.ts:<n>:<n>)…" (E1)
- 2026-12-13T20:13:36Z: First error of group: 337 records from storefront-web: "GET /home <n> <n>ms" (E3)
- 2026-12-13T20:15:00Z: Incident start (as reported)

## Hypotheses

1. **Code change** (Proposed, score 3.25): Commit 16c635641e changed recommendationsFor, which the failing requests' stack frames pass through. The change may have introduced the error.
   - Supporting: E5, E4, E1, E7. Contradicting: none.
   - Supporting: 0.90 (Commit) + 0.85 (Analyzer) + 0.90 (Log) + 0.60 (Log). Contradicting: 0. Score = 3.25.
2. **Release** (Proposed, score 1.40): A deployment or release shortly before the errors changed something besides application code (configuration, dependency versions or infrastructure).
   - Supporting: E2, E1. Contradicting: none.
   - Supporting: 0.50 (Log) + 0.90 (Log). Contradicting: 0. Score = 1.40.
3. **Outside the repository** (Challenged, score 0.95): The errors originate outside this repository: another system answered with an error response. The log says: "Error: recommendations answered 503 Service Unavailable".
   - Supporting: E1, E3. Contradicting: E4.
   - Supporting: 0.90 (Log) + 0.90 (Log). Contradicting: 0.85 (Analyzer). Score = 0.95.

## Test runs

- suspect 16c635641e: jest Error
- parent 48d7d5fad6: jest Error

## Next steps

- Review the diff of 16c635641e for recommendationsFor.
- Revert or patch the change in a staging environment and confirm the error stops.
- Add a test that reproduces the failing input if none exists.

## Evidence

| Ref | Type | Title | Source | Reliability | Origin |
|---|---|---|---|---|---|
| E1 | Log | 337 records from storefront-web: "Error: recommendations answered <n> Service Unavailable at recommendationsFor (/srv/app/src/recommendations.ts:<n>:<n>)…" | log_records/8d45f459-7c18-4928-bc43-a26834c73f6c | 0.90 | Demo |
| E2 | Log | Records mentioning a deployment or release (1) | log_records/cb50b998-713c-4d82-a8f8-cd1614e1db33 | 0.50 | Demo |
| E3 | Log | 337 records from storefront-web: "GET /home <n> <n>ms" | log_records/424a2fe6-d6af-4329-9119-91195a8a4248 | 0.90 | Demo |
| E4 | Analyzer | Stack frame maps to recommendationsFor (src/recommendations.ts:4) | local:l04@16c635641e310f5309e5c2586edf8ae9646cfee3:src/recommendations.ts#L4-L10 | 0.85 | Demo |
| E5 | Commit | Commit 16c635641e: Retry recommendations | local:l04@16c635641e310f5309e5c2586edf8ae9646cfee3 | 0.90 | Demo |
| E6 | SourceFile | Source of recommendationsFor at 16c635641e | local:l04@16c635641e310f5309e5c2586edf8ae9646cfee3:src/recommendations.ts#L4-L10 | 0.95 | Demo |
| E7 | Log | 0 matching error record(s) from storefront-web in the 24 hours before commit 16c635641e |  | 0.60 | Demo |

## Limitations

- triage: No recorded model run matches this triage input (request key 868fab3e9d92). Replay mode never calls a model, so no model output is available. Record a run in live mode or configure a live model.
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
