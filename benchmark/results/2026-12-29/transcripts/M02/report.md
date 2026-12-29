# Incident report: Price pages fail (BENCHMARK DATA)

> **DEMO DATA.** This report is built from demo fixtures, not live evidence.

- Severity: High
- Start: 2026-12-23T12:10:00+00:00
- Generated: 2026-12-29T14:52:31.094329Z by HauntOps from stored records. No model wrote this report.

## Summary

Leading hypothesis: code change, proposed, investigative score 3.25. Commit 3f50e0cd17 changed pricePage, which the failing requests' stack frames pass through. The change may have introduced the error.

The investigative score orders hypotheses by the reliability of supporting minus contradicting evidence. It is not a probability.

## What is known

- Commit 3f50e0cd17: Show prices in local currency (E7)
- 241 records from prices: "Error: exchange rate service answered <n> Too Many Requests at rateFor (/srv/app/src/rates.ts:<n>:<n>) at process.proce…" (E3)
- Stack frame maps to pricePage (src/page.ts:8) (E6)
- 0 matching error record(s) from prices in the 24 hours before commit 3f50e0cd17 (E10)

## What remains unknown

- A test run that shows the failure at the commit and its absence before it.
- No affected service was specified on the incident.
- Metrics (error rate, latency, saturation) for the affected services.
- Deployment records (CI/CD) for the day before the incident.
- Deployment records are not connected, so it is unknown which of these commits were running at the incident.
- A test result that reproduces the failure.

## Timeline

- 2026-12-23T10:15:00Z: Commit ab292c83d6: Say since when the shop exists (E9)
- 2026-12-23T11:00:00Z: Commit 3f50e0cd17: Show prices in local currency (E7)
- 2026-12-23T11:45:00Z: Log records mention a deployment or release (E2)
- 2026-12-23T12:09:02Z: First error of group: 241 records from prices: "GET /prices <n> <n>ms" (E1)
- 2026-12-23T12:09:02Z: First error of group: 241 records from prices: "Error: exchange rate service answered <n> Too Many Requests at rateFor (/srv/app/src/rates.ts:<n>:<n>) at process.proce…" (E3)
- 2026-12-23T12:10:00Z: Incident start (as reported)

## Hypotheses

1. **Code change** (Proposed, score 3.25): Commit 3f50e0cd17 changed pricePage, which the failing requests' stack frames pass through. The change may have introduced the error.
   - Supporting: E7, E6, E3, E10. Contradicting: none.
   - Supporting: 0.90 (Commit) + 0.85 (Analyzer) + 0.90 (Log) + 0.60 (Log). Contradicting: 0. Score = 3.25.
2. **Release** (Proposed, score 1.40): A deployment or release shortly before the errors changed something besides application code (configuration, dependency versions or infrastructure).
   - Supporting: E2, E1. Contradicting: none.
   - Supporting: 0.50 (Log) + 0.90 (Log). Contradicting: 0. Score = 1.40.
3. **Outside the repository** (Challenged, score 0.10): The errors originate outside this repository: a limit set by another system was reached. The log says: "Error: exchange rate service answered 429 Too Many Requests".
   - Supporting: E3, E1. Contradicting: E6, E8.
   - Supporting: 0.90 (Log) + 0.90 (Log). Contradicting: 0.85 (Analyzer) + 0.85 (Analyzer). Score = 0.10.
4. **Other change** (Rejected, score -0.80): Commit ab292c83d6 ("Say since when the shop exists") landed in the window before the incident and may have caused it.
   - Supporting: E9. Contradicting: E6, E8.
   - Supporting: 0.90 (Commit). Contradicting: 0.85 (Analyzer) + 0.85 (Analyzer). Score = -0.80.

## Test runs

- suspect 3f50e0cd17: jest Error
- parent ab292c83d6: jest Error

## Next steps

- Review the diff of 3f50e0cd17 for pricePage.
- Revert or patch the change in a staging environment and confirm the error stops.
- Add a test that reproduces the failing input if none exists.

## Evidence

| Ref | Type | Title | Source | Reliability | Origin |
|---|---|---|---|---|---|
| E1 | Log | 241 records from prices: "GET /prices <n> <n>ms" | log_records/2f05483a-5ae5-462c-a333-ce41e9a10be3 | 0.90 | Demo |
| E2 | Log | Records mentioning a deployment or release (1) | log_records/615ad8b5-25a9-4b62-9c52-e70e0c25fa71 | 0.50 | Demo |
| E3 | Log | 241 records from prices: "Error: exchange rate service answered <n> Too Many Requests at rateFor (/srv/app/src/rates.ts:<n>:<n>) at process.proce…" | log_records/33f6312d-36ff-4348-8840-ac5da4af11ca | 0.90 | Demo |
| E4 | SourceFile | Source of pricePage at 3f50e0cd17 | local:m02@3f50e0cd17d765c35548b14beccc515fd0c31621:src/page.ts#L8-L12 | 0.95 | Demo |
| E5 | SourceFile | Source of rateFor at 3f50e0cd17 | local:m02@3f50e0cd17d765c35548b14beccc515fd0c31621:src/rates.ts#L5-L11 | 0.95 | Demo |
| E6 | Analyzer | Stack frame maps to pricePage (src/page.ts:8) | local:m02@3f50e0cd17d765c35548b14beccc515fd0c31621:src/page.ts#L8-L12 | 0.85 | Demo |
| E7 | Commit | Commit 3f50e0cd17: Show prices in local currency | local:m02@3f50e0cd17d765c35548b14beccc515fd0c31621 | 0.90 | Demo |
| E8 | Analyzer | Stack frame maps to rateFor (src/rates.ts:5) | local:m02@3f50e0cd17d765c35548b14beccc515fd0c31621:src/rates.ts#L5-L11 | 0.85 | Demo |
| E9 | Commit | Commit ab292c83d6: Say since when the shop exists | local:m02@ab292c83d6ebea863b1507aef438ed8b3db7cd2b | 0.90 | Demo |
| E10 | Log | 0 matching error record(s) from prices in the 24 hours before commit 3f50e0cd17 |  | 0.60 | Demo |

## Limitations

- triage: No recorded model run matches this triage input (request key 9c0e5432249b). Replay mode never calls a model, so no model output is available. Record a run in live mode or configure a live model.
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
