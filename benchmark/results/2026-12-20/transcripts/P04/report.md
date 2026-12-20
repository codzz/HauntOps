# Incident report: Refund reconciliation reports mismatches (BENCHMARK DATA)

> **DEMO DATA.** This report is built from demo fixtures, not live evidence.

- Severity: Medium
- Start: 2026-11-13T02:00:00+00:00
- Generated: 2026-12-20T17:43:00.372900Z by HauntOps from stored records. No model wrote this report.

## Summary

Leading hypothesis: other change, challenged, investigative score 0.90. Commit 602abae25d ("Describe reconciliation results") landed in the window before the incident and may have caused it.

The investigative score orders hypotheses by the reliability of supporting minus contradicting evidence. It is not a probability.

## What is known

- Commit 602abae25d: Describe reconciliation results (E2)

## What remains unknown

- Which services are affected (no error group names one).
- No affected service was specified on the incident.
- No log record mentions a deployment or release in the window; the deployment investigator reads CI/CD records.
- Metrics (error rate, latency, saturation) for the affected services.
- Deployment records (CI/CD) for the day before the incident.
- No log evidence in this investigation, so there are no stack frames to map to code.
- Deployment records are not connected, so it is unknown which of these commits were running at the incident.
- A test result that reproduces the failure.

## Timeline

- 2026-11-12T14:15:00Z: Commit 10ca153683: Round refunds per line (E1)
- 2026-11-12T16:30:00Z: Commit 602abae25d: Describe reconciliation results (E2)
- 2026-11-13T02:00:00Z: Incident start (as reported)

## Hypotheses

1. **Other change** (Challenged, score 0.90): Commit 602abae25d ("Describe reconciliation results") landed in the window before the incident and may have caused it.
   - Supporting: E2. Contradicting: none.
   - Supporting: 0.90 (Commit). Contradicting: 0. Score = 0.90.
2. **Other change** (Challenged, score 0.90): Commit 10ca153683 ("Round refunds per line") landed in the window before the incident and may have caused it.
   - Supporting: E1. Contradicting: none.
   - Supporting: 0.90 (Commit). Contradicting: 0. Score = 0.90.

## Next steps

- Check whether code changed by 602abae25d runs in the failing requests.

## Evidence

| Ref | Type | Title | Source | Reliability | Origin |
|---|---|---|---|---|---|
| E1 | Commit | Commit 10ca153683: Round refunds per line | local:p04@10ca1536836f25b9d150ccc1ebae2be004227139 | 0.90 | Demo |
| E2 | Commit | Commit 602abae25d: Describe reconciliation results | local:p04@602abae25db22852c203c9b941c8025da77f5865 | 0.90 | Demo |

## Limitations

- triage: No recorded model run matches this triage input (request key 2ef1d23b4119). Replay mode never calls a model, so no model output is available. Record a run in live mode or configure a live model.
- log investigator: Only error and fatal records are grouped. Warnings and slow requests are not analysed as errors.
- metrics investigator: No Prometheus is connected to this project. Connect it on the Integrations page to compare metrics with the incident time.
- deployment investigator: No CI/CD source is connected to this project. Connect GitHub Actions, GitLab CI, Azure Pipelines or Jenkins on the Integrations page.
- code investigator: Line ranges of suspect symbols are taken at the head commit. Later commits can shift lines, so a change detected in an older commit is approximate.
- test runner: The code investigator found no commit in the window that changed a symbol named by the stack frames.
- analyst critic: Some or all evidence is DEMO DATA from the demo fixtures, not live evidence.
- analyst critic: Tests were not run: No tests were run: there is no suspect commit to test.
