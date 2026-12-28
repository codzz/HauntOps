# Incident report: Parcel tracking events are rejected (BENCHMARK DATA)

> **DEMO DATA.** This report is built from demo fixtures, not live evidence.

- Severity: High
- Start: 2026-11-19T09:30:00+00:00
- Generated: 2026-12-28T17:13:07.601908Z by HauntOps from stored records. No model wrote this report.

## Summary

Leading hypothesis: release, proposed, investigative score 1.40. A deployment or release shortly before the errors changed something besides application code (configuration, dependency versions or infrastructure).

The investigative score orders hypotheses by the reliability of supporting minus contradicting evidence. It is not a probability.

## What is known

- 298 records from tracking: "Rejected carrier event Traceback (most recent call last): File <str>, line <n>, in event_time return parse(payload[<str…" (E2)
- Records mentioning a deployment or release (1) (E1)

## What remains unknown

- Deployment records listing what the release contained.
- No affected service was specified on the incident.
- Metrics (error rate, latency, saturation) for the affected services.
- Deployment records (CI/CD) for the day before the incident.
- Deployment records are not connected, so it is unknown which of these commits were running at the incident.
- A test result that reproduces the failure.

## Timeline

- 2026-11-19T08:45:00Z: Commit 8aea4f2cd1: Update vendored date parser (E5)
- 2026-11-19T09:05:00Z: Commit 2cc64afa68: Read the event name (E3)
- 2026-11-19T09:25:00Z: Log records mention a deployment or release (E1)
- 2026-11-19T09:27:06Z: First error of group: 298 records from tracking: "Rejected carrier event Traceback (most recent call last): File <str>, line <n>, in event_time return parse(payload[<str…" (E2)
- 2026-11-19T09:30:00Z: Incident start (as reported)

## Hypotheses

1. **Release** (Proposed, score 1.40): A deployment or release shortly before the errors changed something besides application code (configuration, dependency versions or infrastructure).
   - Supporting: E1, E2. Contradicting: none.
   - Supporting: 0.50 (Log) + 0.90 (Log). Contradicting: 0. Score = 1.40.
2. **Other change** (Challenged, score 0.05): Commit 2cc64afa68 ("Read the event name") landed in the window before the incident and may have caused it.
   - Supporting: E3. Contradicting: E4.
   - Supporting: 0.90 (Commit). Contradicting: 0.85 (Analyzer). Score = 0.05.
3. **Other change** (Challenged, score 0.05): Commit 8aea4f2cd1 ("Update vendored date parser") landed in the window before the incident and may have caused it.
   - Supporting: E5. Contradicting: E4.
   - Supporting: 0.90 (Commit). Contradicting: 0.85 (Analyzer). Score = 0.05.
4. **Outside the repository** (Rejected, score -0.85): The errors originate outside this repository: in a dependency, the runtime, the database or another service.
   - Supporting: none. Contradicting: E4.
   - Supporting: 0. Contradicting: 0.85 (Analyzer). Score = -0.85.

## Next steps

- Compare configuration and dependency versions between the previous and the current release.
- Connect deployment records (CI/CD) so release contents can be checked.

## Evidence

| Ref | Type | Title | Source | Reliability | Origin |
|---|---|---|---|---|---|
| E1 | Log | Records mentioning a deployment or release (1) | log_records/d12b757a-51ba-4c22-bf8d-a819be889651 | 0.50 | Demo |
| E2 | Log | 298 records from tracking: "Rejected carrier event Traceback (most recent call last): File <str>, line <n>, in event_time return parse(payload[<str…" | log_records/63fef17d-5344-475f-995f-144e935ff344 | 0.90 | Demo |
| E3 | Commit | Commit 2cc64afa68: Read the event name | local:p06@2cc64afa687af2f4383c50e1bfb7a3592f45e8fb | 0.90 | Demo |
| E4 | Analyzer | Stack frame maps to tracking.events.event_time (tracking/events.py:4) | local:p06@2cc64afa687af2f4383c50e1bfb7a3592f45e8fb:tracking/events.py#L4-L5 | 0.85 | Demo |
| E5 | Commit | Commit 8aea4f2cd1: Update vendored date parser | local:p06@8aea4f2cd1c9f84d68c822fed32eae167cd52abb | 0.90 | Demo |
| E6 | SourceFile | Source of tracking.events.event_time at 2cc64afa68 | local:p06@2cc64afa687af2f4383c50e1bfb7a3592f45e8fb:tracking/events.py#L4-L5 | 0.95 | Demo |

## Limitations

- triage: No recorded model run matches this triage input (request key 3ab7b75c6774). Replay mode never calls a model, so no model output is available. Record a run in live mode or configure a live model.
- log investigator: Only error and fatal records are grouped. Warnings and slow requests are not analysed as errors.
- metrics investigator: No Prometheus is connected to this project. Connect it on the Integrations page to compare metrics with the incident time.
- deployment investigator: No CI/CD source is connected to this project. Connect GitHub Actions, GitLab CI, Azure Pipelines or Jenkins on the Integrations page.
- code investigator: Line ranges of suspect symbols are taken at the head commit. Later commits can shift lines, so a change detected in an older commit is approximate.
- test runner: The code investigator found no commit in the window that changed a symbol named by the stack frames.
- analyst critic: Some or all evidence is DEMO DATA from the demo fixtures, not live evidence.
- analyst critic: Tests were not run: No tests were run: there is no suspect commit to test.
