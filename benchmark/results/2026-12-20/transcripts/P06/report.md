# Incident report: Parcel tracking events are rejected (BENCHMARK DATA)

> **DEMO DATA.** This report is built from demo fixtures, not live evidence.

- Severity: High
- Start: 2026-11-19T09:30:00+00:00
- Generated: 2026-12-20T17:43:04.047091Z by HauntOps from stored records. No model wrote this report.

## Summary

Leading hypothesis: code change, challenged, investigative score 2.45. Commit 2cc64afa68 changed tracking.events.event_time, which the failing requests' stack frames pass through. The change may have introduced the error.

The investigative score orders hypotheses by the reliability of supporting minus contradicting evidence. It is not a probability.

## What is known

- Commit 2cc64afa68: Read the event name (E6)
- 298 records from tracking: "Rejected carrier event Traceback (most recent call last): File <str>, line <n>, in event_time return parse(payload[<str…" (E2)
- Stack frame maps to tracking.events.event_time (tracking/events.py:4) (E3)
- 0 matching error record(s) from tracking in the 24 hours before commit 2cc64afa68 (E8)

## What remains unknown

- No affected service was specified on the incident.
- Metrics (error rate, latency, saturation) for the affected services.
- Deployment records (CI/CD) for the day before the incident.
- Deployment records are not connected, so it is unknown which of these commits were running at the incident.

## Timeline

- 2026-11-19T08:45:00Z: Commit 8aea4f2cd1: Update vendored date parser (E5)
- 2026-11-19T09:05:00Z: Commit 2cc64afa68: Read the event name (E6)
- 2026-11-19T09:25:00Z: Log records mention a deployment or release (E1)
- 2026-11-19T09:27:06Z: First error of group: 298 records from tracking: "Rejected carrier event Traceback (most recent call last): File <str>, line <n>, in event_time return parse(payload[<str…" (E2)
- 2026-11-19T09:30:00Z: Incident start (as reported)

## Hypotheses

1. **Code change** (Challenged, score 2.45): Commit 2cc64afa68 changed tracking.events.event_time, which the failing requests' stack frames pass through. The change may have introduced the error.
   - Supporting: E6, E3, E2, E8. Contradicting: E7.
   - Supporting: 0.90 (Commit) + 0.85 (Analyzer) + 0.90 (Log) + 0.60 (Log). Contradicting: 0.80 (Reproduction). Score = 2.45.
2. **Release** (Proposed, score 1.40): A deployment or release shortly before the errors changed something besides application code (configuration, dependency versions or infrastructure).
   - Supporting: E1, E2. Contradicting: none.
   - Supporting: 0.50 (Log) + 0.90 (Log). Contradicting: 0. Score = 1.40.
3. **Other change** (Challenged, score 0.05): Commit 8aea4f2cd1 ("Update vendored date parser") landed in the window before the incident and may have caused it.
   - Supporting: E5. Contradicting: E3.
   - Supporting: 0.90 (Commit). Contradicting: 0.85 (Analyzer). Score = 0.05.
4. **Outside the repository** (Rejected, score -0.85): The errors originate outside this repository: in a dependency, the runtime, the database or another service.
   - Supporting: none. Contradicting: E3.
   - Supporting: 0. Contradicting: 0.85 (Analyzer). Score = -0.85.

## Test runs

- suspect 2cc64afa68: pytest Failed (1 passed, 1 failed)
- parent 8aea4f2cd1: pytest Failed (1 passed, 1 failed)

## Next steps

- Review the diff of 2cc64afa68 for tracking.events.event_time.
- Revert or patch the change in a staging environment and confirm the error stops.
- Add a test that reproduces the failing input if none exists.

## Evidence

| Ref | Type | Title | Source | Reliability | Origin |
|---|---|---|---|---|---|
| E1 | Log | Records mentioning a deployment or release (1) | log_records/26753776-245c-4fc4-9a1b-8aa0c000875e | 0.50 | Demo |
| E2 | Log | 298 records from tracking: "Rejected carrier event Traceback (most recent call last): File <str>, line <n>, in event_time return parse(payload[<str…" | log_records/2b758d69-1270-4910-8b3c-3dab8c7a29f5 | 0.90 | Demo |
| E3 | Analyzer | Stack frame maps to tracking.events.event_time (tracking/events.py:4) | local:p06@2cc64afa687af2f4383c50e1bfb7a3592f45e8fb:tracking/events.py#L4-L5 | 0.85 | Demo |
| E4 | SourceFile | Source of tracking.events.event_time at 2cc64afa68 | local:p06@2cc64afa687af2f4383c50e1bfb7a3592f45e8fb:tracking/events.py#L4-L5 | 0.95 | Demo |
| E5 | Commit | Commit 8aea4f2cd1: Update vendored date parser | local:p06@8aea4f2cd1c9f84d68c822fed32eae167cd52abb | 0.90 | Demo |
| E6 | Commit | Commit 2cc64afa68: Read the event name | local:p06@2cc64afa687af2f4383c50e1bfb7a3592f45e8fb | 0.90 | Demo |
| E7 | Reproduction | Tests fail at 2cc64afa68 and at its parent | test_runs/49f3c9fd-5cea-4752-b5a7-ee8b08d48c52 | 0.80 | Demo |
| E8 | Log | 0 matching error record(s) from tracking in the 24 hours before commit 2cc64afa68 |  | 0.60 | Demo |

## Limitations

- triage: No recorded model run matches this triage input (request key 3ab7b75c6774). Replay mode never calls a model, so no model output is available. Record a run in live mode or configure a live model.
- log investigator: Only error and fatal records are grouped. Warnings and slow requests are not analysed as errors.
- metrics investigator: No Prometheus is connected to this project. Connect it on the Integrations page to compare metrics with the incident time.
- deployment investigator: No CI/CD source is connected to this project. Connect GitHub Actions, GitLab CI, Azure Pipelines or Jenkins on the Integrations page.
- code investigator: Line ranges of suspect symbols are taken at the head commit. Later commits can shift lines, so a change detected in an older commit is approximate.
- test runner: Python packages come only from the sandbox's offline package set (docs/sandbox.md); the sandbox has no network.
- analyst critic: Some or all evidence is DEMO DATA from the demo fixtures, not live evidence.
