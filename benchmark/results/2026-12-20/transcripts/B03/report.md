# Incident report: Users are signed out and cannot sign back in (BENCHMARK DATA)

> **DEMO DATA.** This report is built from demo fixtures, not live evidence.

- Severity: High
- Start: 2026-11-12T09:15:00+00:00
- Generated: 2026-12-20T17:42:24.324860Z by HauntOps from stored records. No model wrote this report.

## Summary

Leading hypothesis: other change, challenged, investigative score 0.90. Commit bce0bd1e86 ("Tighten token clock skew") landed in the window before the incident and may have caused it.

The investigative score orders hypotheses by the reliability of supporting minus contradicting evidence. It is not a probability.

## What is known

- Commit bce0bd1e86: Tighten token clock skew (E3)

## What remains unknown

- Which services are affected (no error group names one).
- No affected service was specified on the incident.
- Metrics (error rate, latency, saturation) for the affected services.
- Deployment records (CI/CD) for the day before the incident.
- The log evidence contains no stack frames in a supported format, so errors cannot be mapped to code.
- Deployment records are not connected, so it is unknown which of these commits were running at the incident.
- A test result that reproduces the failure.

## Timeline

- 2026-11-11T15:30:00Z: Commit f14ccdd114: Log the user agent on sign-in (E2)
- 2026-11-12T08:40:00Z: Commit bce0bd1e86: Tighten token clock skew (E3)
- 2026-11-12T09:08:00Z: Log records mention a deployment or release (E1)
- 2026-11-12T09:15:00Z: Incident start (as reported)

## Hypotheses

1. **Other change** (Challenged, score 0.90): Commit bce0bd1e86 ("Tighten token clock skew") landed in the window before the incident and may have caused it.
   - Supporting: E3. Contradicting: none.
   - Supporting: 0.90 (Commit). Contradicting: 0. Score = 0.90.
2. **Other change** (Challenged, score 0.90): Commit f14ccdd114 ("Log the user agent on sign-in") landed in the window before the incident and may have caused it.
   - Supporting: E2. Contradicting: none.
   - Supporting: 0.90 (Commit). Contradicting: 0. Score = 0.90.
3. **Release** (Challenged, score 0.50): A deployment or release shortly before the errors changed something besides application code (configuration, dependency versions or infrastructure).
   - Supporting: E1. Contradicting: none.
   - Supporting: 0.50 (Log). Contradicting: 0. Score = 0.50.

## Next steps

- Check whether code changed by bce0bd1e86 runs in the failing requests.

## Evidence

| Ref | Type | Title | Source | Reliability | Origin |
|---|---|---|---|---|---|
| E1 | Log | Records mentioning a deployment or release (1) | log_records/e25afec0-01f7-4ab2-9cfe-365ff95cf12a | 0.50 | Demo |
| E2 | Commit | Commit f14ccdd114: Log the user agent on sign-in | local:b03@f14ccdd114218f28cea3d98c465eeb04cddd615c | 0.90 | Demo |
| E3 | Commit | Commit bce0bd1e86: Tighten token clock skew | local:b03@bce0bd1e866ec0bb0eee14057c151bf3c1ec6984 | 0.90 | Demo |

## Limitations

- triage: No recorded model run matches this triage input (request key e3798a1697f7). Replay mode never calls a model, so no model output is available. Record a run in live mode or configure a live model.
- log investigator: Only error and fatal records are grouped. Warnings and slow requests are not analysed as errors.
- metrics investigator: No Prometheus is connected to this project. Connect it on the Integrations page to compare metrics with the incident time.
- deployment investigator: No CI/CD source is connected to this project. Connect GitHub Actions, GitLab CI, Azure Pipelines or Jenkins on the Integrations page.
- code investigator: Line ranges of suspect symbols are taken at the head commit. Later commits can shift lines, so a change detected in an older commit is approximate.
- test runner: The code investigator found no commit in the window that changed a symbol named by the stack frames.
- analyst critic: Some or all evidence is DEMO DATA from the demo fixtures, not live evidence.
- analyst critic: Tests were not run: No tests were run: there is no suspect commit to test.
