# Incident report: Product pages fail everywhere (BENCHMARK DATA)

> **DEMO DATA.** This report is built from demo fixtures, not live evidence.

- Severity: Critical
- Start: 2026-11-28T19:45:00+00:00
- Generated: 2026-12-27T17:48:13.548645Z by HauntOps from stored records. No model wrote this report.

## Summary

Leading hypothesis: outside the repository, proposed, investigative score 2.70. The errors originate outside this repository: a network connection was refused. The log says: "Error: connect ECONNREFUSED 10.20.4.12:6379".

The investigative score orders hypotheses by the reliability of supporting minus contradicting evidence. It is not a probability.

## What is known

- 368 records from catalog-web: "Error: connect ECONNREFUSED <n>.<n>:<n> at TCPConnectWrap.afterConnect [as oncomplete] (node:net:<n>:<n>)" (E3)
- 42 records from catalog-web: "Cache client: connection lost, reconnecting" (E1)
- 368 records from catalog-web: "GET /products/{sku} <n> <n>ms" (E2)

## What remains unknown

- No affected service was specified on the incident.
- Metrics (error rate, latency, saturation) for the affected services.
- Deployment records (CI/CD) for the day before the incident.
- The log evidence contains no stack frames in a supported format, so errors cannot be mapped to code.
- Deployment records are not connected, so it is unknown which of these commits were running at the incident.
- A test result that reproduces the failure.

## Timeline

- 2026-11-28T15:30:00Z: Commit aeb341a802: Add to wishlist (E6)
- 2026-11-28T18:20:00Z: Commit 42f585fdec: Show average ratings (E5)
- 2026-11-28T18:50:00Z: Log records mention a deployment or release (E4)
- 2026-11-28T19:44:00Z: First error of group: 42 records from catalog-web: "Cache client: connection lost, reconnecting" (E1)
- 2026-11-28T19:44:06Z: First error of group: 368 records from catalog-web: "GET /products/{sku} <n> <n>ms" (E2)
- 2026-11-28T19:44:06Z: First error of group: 368 records from catalog-web: "Error: connect ECONNREFUSED <n>.<n>:<n> at TCPConnectWrap.afterConnect [as oncomplete] (node:net:<n>:<n>)" (E3)
- 2026-11-28T19:45:00Z: Incident start (as reported)

## Hypotheses

1. **Outside the repository** (Proposed, score 2.70): The errors originate outside this repository: a network connection was refused. The log says: "Error: connect ECONNREFUSED 10.20.4.12:6379".
   - Supporting: E3, E1, E2. Contradicting: none.
   - Supporting: 0.90 (Log) + 0.90 (Log) + 0.90 (Log). Contradicting: 0. Score = 2.70.
2. **Release** (Proposed, score 1.40): A deployment or release shortly before the errors changed something besides application code (configuration, dependency versions or infrastructure).
   - Supporting: E4, E1. Contradicting: none.
   - Supporting: 0.50 (Log) + 0.90 (Log). Contradicting: 0. Score = 1.40.
3. **Other change** (Challenged, score 0.90): Commit 42f585fdec ("Show average ratings") landed in the window before the incident and may have caused it.
   - Supporting: E5. Contradicting: none.
   - Supporting: 0.90 (Commit). Contradicting: 0. Score = 0.90.
4. **Other change** (Challenged, score 0.90): Commit aeb341a802 ("Add to wishlist") landed in the window before the incident and may have caused it.
   - Supporting: E6. Contradicting: none.
   - Supporting: 0.90 (Commit). Contradicting: 0. Score = 0.90.

## Next steps

- Check the health and recent changes of the services and dependencies the failing requests call.

## Evidence

| Ref | Type | Title | Source | Reliability | Origin |
|---|---|---|---|---|---|
| E1 | Log | 42 records from catalog-web: "Cache client: connection lost, reconnecting" | log_records/6ea36c0a-caa3-47a8-8c55-4f9a288699eb | 0.90 | Demo |
| E2 | Log | 368 records from catalog-web: "GET /products/{sku} <n> <n>ms" | log_records/abcddc53-4d28-4041-9f92-2c18de0aa47c | 0.90 | Demo |
| E3 | Log | 368 records from catalog-web: "Error: connect ECONNREFUSED <n>.<n>:<n> at TCPConnectWrap.afterConnect [as oncomplete] (node:net:<n>:<n>)" | log_records/002e3269-bb41-4668-8dba-39284e003fe7 | 0.90 | Demo |
| E4 | Log | Records mentioning a deployment or release (1) | log_records/e2d6f228-b661-497f-ab9f-d5413e8f43d1 | 0.50 | Demo |
| E5 | Commit | Commit 42f585fdec: Show average ratings | local:t06@42f585fdecb7eb969ffd53a76f90ac619e3eff38 | 0.90 | Demo |
| E6 | Commit | Commit aeb341a802: Add to wishlist | local:t06@aeb341a8029af6cd5945154c668853fa2ffcfe76 | 0.90 | Demo |

## Limitations

- triage: No recorded model run matches this triage input (request key a8257a7b2833). Replay mode never calls a model, so no model output is available. Record a run in live mode or configure a live model.
- log investigator: Only error and fatal records are grouped. Warnings and slow requests are not analysed as errors.
- metrics investigator: No Prometheus is connected to this project. Connect it on the Integrations page to compare metrics with the incident time.
- deployment investigator: No CI/CD source is connected to this project. Connect GitHub Actions, GitLab CI, Azure Pipelines or Jenkins on the Integrations page.
- code investigator: Line ranges of suspect symbols are taken at the head commit. Later commits can shift lines, so a change detected in an older commit is approximate.
- test runner: The code investigator found no commit in the window that changed a symbol named by the stack frames.
- analyst critic: Some or all evidence is DEMO DATA from the demo fixtures, not live evidence.
- analyst critic: Tests were not run: No tests were run: there is no suspect commit to test.
