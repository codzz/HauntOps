# Incident report: New orders are not found after checkout (BENCHMARK DATA)

> **DEMO DATA.** This report is built from demo fixtures, not live evidence.

- Severity: High
- Start: 2026-12-05T18:10:00+00:00
- Generated: 2026-12-29T14:52:58.078094Z by HauntOps from stored records. No model wrote this report.

## Summary

Leading hypothesis: other change, challenged, investigative score 0.90. Commit 5d81f5c6a0 ("Show the total on the order page") landed in the window before the incident and may have caused it.

The investigative score orders hypotheses by the reliability of supporting minus contradicting evidence. It is not a probability.

## What is known

- Commit 5d81f5c6a0: Show the total on the order page (E2)

## What remains unknown

- Which services are affected (no error group names one).
- No affected service was specified on the incident.
- No log record mentions a deployment or release in the window; the deployment investigator reads CI/CD records.
- Metrics (error rate, latency, saturation) for the affected services.
- Deployment records (CI/CD) for the day before the incident.
- The log evidence contains no stack frames in a supported format, so errors cannot be mapped to code.
- Deployment records are not connected, so it is unknown which of these commits were running at the incident.
- A test result that reproduces the failure.

## Timeline

- 2026-12-05T16:50:00Z: Commit 5d81f5c6a0: Show the total on the order page (E2)
- 2026-12-05T18:10:00Z: Incident start (as reported)

## Hypotheses

1. **Other change** (Challenged, score 0.90): Commit 5d81f5c6a0 ("Show the total on the order page") landed in the window before the incident and may have caused it.
   - Supporting: E2. Contradicting: none.
   - Supporting: 0.90 (Commit). Contradicting: 0. Score = 0.90.
2. **Outside the repository** (Challenged, score 0.70): No errors were logged, but a repeated warning points outside this repository: a database copy was behind the original. The log says: "Read replica is 90 seconds behind the primary".
   - Supporting: E1. Contradicting: none.
   - Supporting: 0.70 (Log). Contradicting: 0. Score = 0.70.

## Next steps

- Check whether code changed by 5d81f5c6a0 runs in the failing requests.

## Evidence

| Ref | Type | Title | Source | Reliability | Origin |
|---|---|---|---|---|---|
| E1 | Log | 48 records from shop: "Read replica is <n> seconds behind the primary" | log_records/7f2c4a1d-63b6-453a-b8bb-d41eb74c0981 | 0.70 | Demo |
| E2 | Commit | Commit 5d81f5c6a0: Show the total on the order page | local:o05@5d81f5c6a024d98969153203bf01a824cde93482 | 0.90 | Demo |

## Limitations

- triage: No recorded model run matches this triage input (request key 4fd6d2e02408). Replay mode never calls a model, so no model output is available. Record a run in live mode or configure a live model.
- log investigator: Only error and fatal records are grouped. Warnings and slow requests are not analysed as errors.
- metrics investigator: No Prometheus is connected to this project. Connect it on the Integrations page to compare metrics with the incident time.
- deployment investigator: No CI/CD source is connected to this project. Connect GitHub Actions, GitLab CI, Azure Pipelines or Jenkins on the Integrations page.
- code investigator: Line ranges of suspect symbols are taken at the head commit. Later commits can shift lines, so a change detected in an older commit is approximate.
- test runner: The code investigator found no commit in the window that changed a symbol named by the stack frames.
- analyst critic: Some or all evidence is DEMO DATA from the demo fixtures, not live evidence.
- analyst critic: Tests were not run: No tests were run: there is no suspect commit to test.
