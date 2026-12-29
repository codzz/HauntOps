# Incident report: New products do not appear in search (BENCHMARK DATA)

> **DEMO DATA.** This report is built from demo fixtures, not live evidence.

- Severity: Medium
- Start: 2026-12-19T08:30:00+00:00
- Generated: 2026-12-29T14:52:45.417907Z by HauntOps from stored records. No model wrote this report.

## Summary

Leading hypothesis: code change, proposed, investigative score 3.25. Commit 4b3a4995c3 changed indexProduct, which the failing requests' stack frames pass through. The change may have introduced the error.

The investigative score orders hypotheses by the reliability of supporting minus contradicting evidence. It is not a probability.

## What is known

- Commit 4b3a4995c3: Trim product names before indexing (E5)
- 153 records from search: "ResponseError: cluster_block_exception: index [products] blocked by: [FORBIDDEN/<n>/index read-only / allow delete (api…" (E1)
- Stack frame maps to indexProduct (src/indexer.ts:10) (E4)
- 0 matching error record(s) from search in the 24 hours before commit 4b3a4995c3 (E7)

## What remains unknown

- A test run that shows the failure at the commit and its absence before it.
- No affected service was specified on the incident.
- No log record mentions a deployment or release in the window; the deployment investigator reads CI/CD records.
- Metrics (error rate, latency, saturation) for the affected services.
- Deployment records (CI/CD) for the day before the incident.
- Deployment records are not connected, so it is unknown which of these commits were running at the incident.
- A test result that reproduces the failure.

## Timeline

- 2026-12-19T06:45:00Z: Commit 4b3a4995c3: Trim product names before indexing (E5)
- 2026-12-19T07:30:00Z: Commit d96a2aac3a: Search in lower case (E6)
- 2026-12-19T08:29:41Z: First error of group: 153 records from search: "ResponseError: cluster_block_exception: index [products] blocked by: [FORBIDDEN/<n>/index read-only / allow delete (api…" (E1)
- 2026-12-19T08:29:41Z: First error of group: 153 records from search: "PUT /products/{id} <n> <n>ms" (E2)
- 2026-12-19T08:30:00Z: Incident start (as reported)

## Hypotheses

1. **Code change** (Proposed, score 3.25): Commit 4b3a4995c3 changed indexProduct, which the failing requests' stack frames pass through. The change may have introduced the error.
   - Supporting: E5, E4, E1, E7. Contradicting: none.
   - Supporting: 0.90 (Commit) + 0.85 (Analyzer) + 0.90 (Log) + 0.60 (Log). Contradicting: 0. Score = 3.25.
2. **Other change** (Challenged, score 0.05): Commit d96a2aac3a ("Search in lower case") landed in the window before the incident and may have caused it.
   - Supporting: E6. Contradicting: E4.
   - Supporting: 0.90 (Commit). Contradicting: 0.85 (Analyzer). Score = 0.05.
3. **Outside the repository** (Challenged, score 0.05): The errors originate outside this repository: in a dependency, the runtime, the database or another service.
   - Supporting: E2. Contradicting: E4.
   - Supporting: 0.90 (Log). Contradicting: 0.85 (Analyzer). Score = 0.05.

## Test runs

- suspect 4b3a4995c3: jest Error
- parent 8aebb36fd3: jest Error

## Next steps

- Review the diff of 4b3a4995c3 for indexProduct.
- Revert or patch the change in a staging environment and confirm the error stops.
- Add a test that reproduces the failing input if none exists.

## Evidence

| Ref | Type | Title | Source | Reliability | Origin |
|---|---|---|---|---|---|
| E1 | Log | 153 records from search: "ResponseError: cluster_block_exception: index [products] blocked by: [FORBIDDEN/<n>/index read-only / allow delete (api…" | log_records/64cfc940-614f-4144-b23d-821994b93a5b | 0.90 | Demo |
| E2 | Log | 153 records from search: "PUT /products/{id} <n> <n>ms" | log_records/28f95569-3c61-465c-8ce4-3d6e47f2f7c8 | 0.90 | Demo |
| E3 | SourceFile | Source of indexProduct at d96a2aac3a | local:n06@d96a2aac3ad3f3e9f59f206a643f66c4d068e139:src/indexer.ts#L10-L12 | 0.95 | Demo |
| E4 | Analyzer | Stack frame maps to indexProduct (src/indexer.ts:10) | local:n06@d96a2aac3ad3f3e9f59f206a643f66c4d068e139:src/indexer.ts#L10-L12 | 0.85 | Demo |
| E5 | Commit | Commit 4b3a4995c3: Trim product names before indexing | local:n06@4b3a4995c3cacce3a1e1aafea91d91d03519c9c2 | 0.90 | Demo |
| E6 | Commit | Commit d96a2aac3a: Search in lower case | local:n06@d96a2aac3ad3f3e9f59f206a643f66c4d068e139 | 0.90 | Demo |
| E7 | Log | 0 matching error record(s) from search in the 24 hours before commit 4b3a4995c3 |  | 0.60 | Demo |

## Limitations

- triage: No recorded model run matches this triage input (request key 798272d297d7). Replay mode never calls a model, so no model output is available. Record a run in live mode or configure a live model.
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
