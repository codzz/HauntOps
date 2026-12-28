# Incident report: Product photos have no thumbnails (BENCHMARK DATA)

> **DEMO DATA.** This report is built from demo fixtures, not live evidence.

- Severity: High
- Start: 2026-12-12T16:30:00+00:00
- Generated: 2026-12-28T16:21:13.961866Z by HauntOps from stored records. No model wrote this report.

## Summary

Leading hypothesis: code change, proposed, investigative score 3.25. Commit af6dbb879e changed makeThumbnail, which the failing requests' stack frames pass through. The change may have introduced the error.

The investigative score orders hypotheses by the reliability of supporting minus contradicting evidence. It is not a probability.

## What is known

- Commit af6dbb879e: Keep originals while resizing (E5)
- 104 records from media: "Error: ENOSPC: no space left on device, write at async writeFile (node:internal/fs/promises:<n>:<n>) at async makeThumb…" (E2)
- Stack frame maps to makeThumbnail (src/thumbnails.ts:8) (E4)
- 0 matching error record(s) from media in the 24 hours before commit af6dbb879e (E6)

## What remains unknown

- A test run that shows the failure at the commit and its absence before it.
- No affected service was specified on the incident.
- No log record mentions a deployment or release in the window; the deployment investigator reads CI/CD records.
- Metrics (error rate, latency, saturation) for the affected services.
- Deployment records (CI/CD) for the day before the incident.
- Deployment records are not connected, so it is unknown which of these commits were running at the incident.
- A test result that reproduces the failure.

## Timeline

- 2026-12-12T13:45:00Z: Commit af6dbb879e: Keep originals while resizing (E5)
- 2026-12-12T16:28:05Z: First error of group: 104 records from media: "POST /photos <n> <n>ms" (E1)
- 2026-12-12T16:28:05Z: First error of group: 104 records from media: "Error: ENOSPC: no space left on device, write at async writeFile (node:internal/fs/promises:<n>:<n>) at async makeThumb…" (E2)
- 2026-12-12T16:30:00Z: Incident start (as reported)

## Hypotheses

1. **Code change** (Proposed, score 3.25): Commit af6dbb879e changed makeThumbnail, which the failing requests' stack frames pass through. The change may have introduced the error.
   - Supporting: E5, E4, E2, E6. Contradicting: none.
   - Supporting: 0.90 (Commit) + 0.85 (Analyzer) + 0.90 (Log) + 0.60 (Log). Contradicting: 0. Score = 3.25.
2. **Outside the repository** (Challenged, score 0.95): The errors originate outside this repository: a disk or storage quota was full. The log says: "Error: ENOSPC: no space left on device, write".
   - Supporting: E2, E1. Contradicting: E4.
   - Supporting: 0.90 (Log) + 0.90 (Log). Contradicting: 0.85 (Analyzer). Score = 0.95.

## Test runs

- suspect af6dbb879e: jest Error
- parent 33f9d4b5ce: jest Error

## Next steps

- Review the diff of af6dbb879e for makeThumbnail.
- Revert or patch the change in a staging environment and confirm the error stops.
- Add a test that reproduces the failing input if none exists.

## Evidence

| Ref | Type | Title | Source | Reliability | Origin |
|---|---|---|---|---|---|
| E1 | Log | 104 records from media: "POST /photos <n> <n>ms" | log_records/92bb865e-0b09-4e5f-84cb-0a321953eaf8 | 0.90 | Demo |
| E2 | Log | 104 records from media: "Error: ENOSPC: no space left on device, write at async writeFile (node:internal/fs/promises:<n>:<n>) at async makeThumb…" | log_records/eda40bea-c880-4725-aea8-d1f5ab54e0d8 | 0.90 | Demo |
| E3 | SourceFile | Source of makeThumbnail at af6dbb879e | local:l03@af6dbb879e9510ad66a22140ceb0d44ff0fee7c3:src/thumbnails.ts#L8-L15 | 0.95 | Demo |
| E4 | Analyzer | Stack frame maps to makeThumbnail (src/thumbnails.ts:8) | local:l03@af6dbb879e9510ad66a22140ceb0d44ff0fee7c3:src/thumbnails.ts#L8-L15 | 0.85 | Demo |
| E5 | Commit | Commit af6dbb879e: Keep originals while resizing | local:l03@af6dbb879e9510ad66a22140ceb0d44ff0fee7c3 | 0.90 | Demo |
| E6 | Log | 0 matching error record(s) from media in the 24 hours before commit af6dbb879e |  | 0.60 | Demo |

## Limitations

- triage: No recorded model run matches this triage input (request key 6911f75966dc). Replay mode never calls a model, so no model output is available. Record a run in live mode or configure a live model.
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
