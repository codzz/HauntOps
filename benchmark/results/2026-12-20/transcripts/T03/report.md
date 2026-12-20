# Incident report: Valid coupons are rejected as expired (BENCHMARK DATA)

> **DEMO DATA.** This report is built from demo fixtures, not live evidence.

- Severity: Medium
- Start: 2026-11-15T08:00:00+00:00
- Generated: 2026-12-20T17:43:15.897786Z by HauntOps from stored records. No model wrote this report.

## Summary

Leading hypothesis: other change, challenged, investigative score 0.90. Commit 9f044b02cd ("Normalise coupon codes") landed in the window before the incident and may have caused it.

The investigative score orders hypotheses by the reliability of supporting minus contradicting evidence. It is not a probability.

## What is known

- Commit 9f044b02cd: Normalise coupon codes (E2)

## What remains unknown

- Which services are affected (no error group names one).
- No affected service was specified on the incident.
- Metrics (error rate, latency, saturation) for the affected services.
- Deployment records (CI/CD) for the day before the incident.
- The log evidence contains no stack frames in a supported format, so errors cannot be mapped to code.
- Deployment records are not connected, so it is unknown which of these commits were running at the incident.
- A test result that reproduces the failure.

## Timeline

- 2026-11-14T18:20:00Z: Commit 522eac2cbd: Compare coupon dates in local time (E3)
- 2026-11-15T07:10:00Z: Commit 9f044b02cd: Normalise coupon codes (E2)
- 2026-11-15T07:38:00Z: Log records mention a deployment or release (E1)
- 2026-11-15T08:00:00Z: Incident start (as reported)

## Hypotheses

1. **Other change** (Challenged, score 0.90): Commit 9f044b02cd ("Normalise coupon codes") landed in the window before the incident and may have caused it.
   - Supporting: E2. Contradicting: none.
   - Supporting: 0.90 (Commit). Contradicting: 0. Score = 0.90.
2. **Other change** (Challenged, score 0.90): Commit 522eac2cbd ("Compare coupon dates in local time") landed in the window before the incident and may have caused it.
   - Supporting: E3. Contradicting: none.
   - Supporting: 0.90 (Commit). Contradicting: 0. Score = 0.90.
3. **Release** (Challenged, score 0.50): A deployment or release shortly before the errors changed something besides application code (configuration, dependency versions or infrastructure).
   - Supporting: E1. Contradicting: none.
   - Supporting: 0.50 (Log). Contradicting: 0. Score = 0.50.

## Next steps

- Check whether code changed by 9f044b02cd runs in the failing requests.

## Evidence

| Ref | Type | Title | Source | Reliability | Origin |
|---|---|---|---|---|---|
| E1 | Log | Records mentioning a deployment or release (1) | log_records/4a25120a-bba9-4edc-af30-134b3d513ad4 | 0.50 | Demo |
| E2 | Commit | Commit 9f044b02cd: Normalise coupon codes | local:t03@9f044b02cdecf34ef83dd1a7c76a8824c0c56f5c | 0.90 | Demo |
| E3 | Commit | Commit 522eac2cbd: Compare coupon dates in local time | local:t03@522eac2cbd7ee8ebaaf55d471ed73d2392641a5e | 0.90 | Demo |

## Limitations

- triage: No recorded model run matches this triage input (request key 34dda661f9ce). Replay mode never calls a model, so no model output is available. Record a run in live mode or configure a live model.
- log investigator: Only error and fatal records are grouped. Warnings and slow requests are not analysed as errors.
- metrics investigator: No Prometheus is connected to this project. Connect it on the Integrations page to compare metrics with the incident time.
- deployment investigator: No CI/CD source is connected to this project. Connect GitHub Actions, GitLab CI, Azure Pipelines or Jenkins on the Integrations page.
- code investigator: Line ranges of suspect symbols are taken at the head commit. Later commits can shift lines, so a change detected in an older commit is approximate.
- test runner: The code investigator found no commit in the window that changed a symbol named by the stack frames.
- analyst critic: Some or all evidence is DEMO DATA from the demo fixtures, not live evidence.
- analyst critic: Tests were not run: No tests were run: there is no suspect commit to test.
