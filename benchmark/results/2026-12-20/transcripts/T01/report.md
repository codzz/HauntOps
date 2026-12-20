# Incident report: Cart page errors for some customers (BENCHMARK DATA)

> **DEMO DATA.** This report is built from demo fixtures, not live evidence.

- Severity: High
- Start: 2026-11-06T12:20:00+00:00
- Generated: 2026-12-20T17:43:11.830659Z by HauntOps from stored records. No model wrote this report.

## Summary

Leading hypothesis: code change, proposed, investigative score 3.25. Commit e0e908641b changed cartTotal, which the failing requests' stack frames pass through. The change may have introduced the error.

The investigative score orders hypotheses by the reliability of supporting minus contradicting evidence. It is not a probability.

## What is known

- Commit e0e908641b: Support gift items in the cart (E4)
- 37 records from cart: "TypeError: Cannot read properties of undefined (reading <str>) at cartTotal (/srv/app/src/cart.ts:<n>:<n>) at Layer.han…" (E1)
- Stack frame maps to cartTotal (src/cart.ts:15) (E7)
- 0 matching error record(s) from cart in the 24 hours before commit e0e908641b (E8)

## What remains unknown

- A test run that shows the failure at the commit and its absence before it.
- No affected service was specified on the incident.
- Metrics (error rate, latency, saturation) for the affected services.
- Deployment records (CI/CD) for the day before the incident.
- Deployment records are not connected, so it is unknown which of these commits were running at the incident.
- A test result that reproduces the failure.

## Timeline

- 2026-11-05T16:00:00Z: Commit f35030c96b: Format prices with their currency (E6)
- 2026-11-06T11:30:00Z: Commit e0e908641b: Support gift items in the cart (E4)
- 2026-11-06T12:16:00Z: Log records mention a deployment or release (E2)
- 2026-11-06T12:19:36Z: First error of group: 37 records from cart: "TypeError: Cannot read properties of undefined (reading <str>) at cartTotal (/srv/app/src/cart.ts:<n>:<n>) at Layer.han…" (E1)
- 2026-11-06T12:19:36Z: First error of group: 37 records from cart: "GET /cart/total <n> <n>ms" (E3)
- 2026-11-06T12:20:00Z: Incident start (as reported)

## Hypotheses

1. **Code change** (Proposed, score 3.25): Commit e0e908641b changed cartTotal, which the failing requests' stack frames pass through. The change may have introduced the error.
   - Supporting: E4, E7, E1, E8. Contradicting: none.
   - Supporting: 0.90 (Commit) + 0.85 (Analyzer) + 0.90 (Log) + 0.60 (Log). Contradicting: 0. Score = 3.25.
2. **Release** (Proposed, score 1.40): A deployment or release shortly before the errors changed something besides application code (configuration, dependency versions or infrastructure).
   - Supporting: E2, E1. Contradicting: none.
   - Supporting: 0.50 (Log) + 0.90 (Log). Contradicting: 0. Score = 1.40.
3. **Other change** (Challenged, score 0.05): Commit f35030c96b ("Format prices with their currency") landed in the window before the incident and may have caused it.
   - Supporting: E6. Contradicting: E7.
   - Supporting: 0.90 (Commit). Contradicting: 0.85 (Analyzer). Score = 0.05.
4. **Outside the repository** (Challenged, score 0.05): The errors originate outside this repository: in a dependency, the runtime, the database or another service.
   - Supporting: E3. Contradicting: E7.
   - Supporting: 0.90 (Log). Contradicting: 0.85 (Analyzer). Score = 0.05.

## Test runs

- suspect e0e908641b: jest Error
- parent f35030c96b: jest Error

## Next steps

- Review the diff of e0e908641b for cartTotal.
- Revert or patch the change in a staging environment and confirm the error stops.
- Add a test that reproduces the failing input if none exists.

## Evidence

| Ref | Type | Title | Source | Reliability | Origin |
|---|---|---|---|---|---|
| E1 | Log | 37 records from cart: "TypeError: Cannot read properties of undefined (reading <str>) at cartTotal (/srv/app/src/cart.ts:<n>:<n>) at Layer.han…" | log_records/99600f08-5b86-4292-b314-119d624e22af | 0.90 | Demo |
| E2 | Log | Records mentioning a deployment or release (1) | log_records/f07060a7-2c8d-4c31-b69e-1645abcfe2ba | 0.50 | Demo |
| E3 | Log | 37 records from cart: "GET /cart/total <n> <n>ms" | log_records/35d047dc-617e-4bce-b38f-8e7f66a3b774 | 0.90 | Demo |
| E4 | Commit | Commit e0e908641b: Support gift items in the cart | local:t01@e0e908641b17f58823f353827a4d0588a66f14b2 | 0.90 | Demo |
| E5 | SourceFile | Source of cartTotal at e0e908641b | local:t01@e0e908641b17f58823f353827a4d0588a66f14b2:src/cart.ts#L15-L22 | 0.95 | Demo |
| E6 | Commit | Commit f35030c96b: Format prices with their currency | local:t01@f35030c96b4969887cdb83be1af346a0d3cd0c04 | 0.90 | Demo |
| E7 | Analyzer | Stack frame maps to cartTotal (src/cart.ts:15) | local:t01@e0e908641b17f58823f353827a4d0588a66f14b2:src/cart.ts#L15-L22 | 0.85 | Demo |
| E8 | Log | 0 matching error record(s) from cart in the 24 hours before commit e0e908641b |  | 0.60 | Demo |

## Limitations

- triage: No recorded model run matches this triage input (request key 65bc8d559910). Replay mode never calls a model, so no model output is available. Record a run in live mode or configure a live model.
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
