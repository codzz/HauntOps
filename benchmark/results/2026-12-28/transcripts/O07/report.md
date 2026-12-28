# Incident report: Shipping prices are missing (BENCHMARK DATA)

> **DEMO DATA.** This report is built from demo fixtures, not live evidence.

- Severity: High
- Start: 2026-12-08T02:00:00+00:00
- Generated: 2026-12-28T16:21:39.996936Z by HauntOps from stored records. No model wrote this report.

## Summary

Leading hypothesis: other change, challenged, investigative score 0.15. Commit 62b8357c9e ("Keep the delivery time with each rate") landed in the window before the incident and may have caused it.

The investigative score orders hypotheses by the reliability of supporting minus contradicting evidence. It is not a probability.

## What is known

- Commit 62b8357c9e: Keep the delivery time with each rate (E4)

## What remains unknown

- Which services are affected (no error group names one).
- No affected service was specified on the incident.
- No log record mentions a deployment or release in the window; the deployment investigator reads CI/CD records.
- Metrics (error rate, latency, saturation) for the affected services.
- Deployment records (CI/CD) for the day before the incident.
- Deployment records are not connected, so it is unknown which of these commits were running at the incident.
- A test result that reproduces the failure.

## Timeline

- 2026-12-07T23:35:00Z: Commit 62b8357c9e: Keep the delivery time with each rate (E4)
- 2026-12-08T02:00:00Z: Incident start (as reported)
- 2026-12-08T02:00:14Z: First error of group: 200 records from shipping: "Unhandled exception while handling GET /shipping/rates: System.Text.Json.JsonException: <str> is an invalid start of a …" (E1)
- 2026-12-08T02:00:14Z: First error of group: 200 records from shipping: "GET /shipping/rates <n> <n>ms" (E2)

## Hypotheses

1. **Other change** (Challenged, score 0.15): Commit 62b8357c9e ("Keep the delivery time with each rate") landed in the window before the incident and may have caused it.
   - Supporting: E4. Contradicting: E3.
   - Supporting: 0.90 (Commit). Contradicting: 0.75 (Analyzer). Score = 0.15.
2. **Outside the repository** (Challenged, score 0.15): The errors originate outside this repository: in a dependency, the runtime, the database or another service.
   - Supporting: E2. Contradicting: E3.
   - Supporting: 0.90 (Log). Contradicting: 0.75 (Analyzer). Score = 0.15.

## Next steps

- Check whether code changed by 62b8357c9e runs in the failing requests.

## Evidence

| Ref | Type | Title | Source | Reliability | Origin |
|---|---|---|---|---|---|
| E1 | Log | 200 records from shipping: "Unhandled exception while handling GET /shipping/rates: System.Text.Json.JsonException: <str> is an invalid start of a …" | log_records/ee1c9a8e-6207-41c9-9701-be72ffcae3da | 0.90 | Demo |
| E2 | Log | 200 records from shipping: "GET /shipping/rates <n> <n>ms" | log_records/441836e2-bc35-4eee-b6f4-f4860eb2ef15 | 0.90 | Demo |
| E3 | Analyzer | Stack frame maps to Shipping.CarrierRates.Read (src/Shipping/CarrierRates.cs:9) | local:o07@62b8357c9e865934b07e526468deee87c5daf6e7:src/Shipping/CarrierRates.cs#L9-L9 | 0.75 | Demo |
| E4 | Commit | Commit 62b8357c9e: Keep the delivery time with each rate | local:o07@62b8357c9e865934b07e526468deee87c5daf6e7 | 0.90 | Demo |
| E5 | SourceFile | Source of Shipping.CarrierRates.Read at 62b8357c9e | local:o07@62b8357c9e865934b07e526468deee87c5daf6e7:src/Shipping/CarrierRates.cs#L9-L9 | 0.95 | Demo |

## Limitations

- triage: No recorded model run matches this triage input (request key daad81fb80aa). Replay mode never calls a model, so no model output is available. Record a run in live mode or configure a live model.
- log investigator: Only error and fatal records are grouped. Warnings and slow requests are not analysed as errors.
- metrics investigator: No Prometheus is connected to this project. Connect it on the Integrations page to compare metrics with the incident time.
- deployment investigator: No CI/CD source is connected to this project. Connect GitHub Actions, GitLab CI, Azure Pipelines or Jenkins on the Integrations page.
- code investigator: Line ranges of suspect symbols are taken at the head commit. Later commits can shift lines, so a change detected in an older commit is approximate.
- test runner: The code investigator found no commit in the window that changed a symbol named by the stack frames.
- analyst critic: Some or all evidence is DEMO DATA from the demo fixtures, not live evidence.
- analyst critic: Tests were not run: No tests were run: there is no suspect commit to test.
