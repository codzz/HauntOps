# Incident report: Some customers cannot choose a delivery date (BENCHMARK DATA)

> **DEMO DATA.** This report is built from demo fixtures, not live evidence.

- Severity: Medium
- Start: 2026-11-18T08:05:00+00:00
- Generated: 2026-12-20T17:42:43.422241Z by HauntOps from stored records. No model wrote this report.

## Summary

Leading hypothesis: code change, proposed, investigative score 2.80. Commit df02d05344 changed Delivery.DeliveryDateParser.Parse, which the failing requests' stack frames pass through. The change may have introduced the error.

The investigative score orders hypotheses by the reliability of supporting minus contradicting evidence. It is not a probability.

## What is known

- Commit df02d05344: Use the request culture for dates (E5)
- 39 records from delivery: "Unhandled exception while handling POST /api/delivery/slot: System.FormatException: String <str> was not recognized as …" (E2)
- 0 matching error record(s) from delivery in the 24 hours before commit df02d05344 (E9)
- Stack frame maps to Delivery.DeliveryDateParser.Parse (src/Delivery/DeliveryDateParser.cs:8) (E6)

## What remains unknown

- A test run that shows the failure at the commit and its absence before it.
- No affected service was specified on the incident.
- Metrics (error rate, latency, saturation) for the affected services.
- Deployment records (CI/CD) for the day before the incident.
- Deployment records are not connected, so it is unknown which of these commits were running at the incident.

## Timeline

- 2026-11-17T11:00:00Z: Commit 342b8cbf75: Expose the delivery window length (E7)
- 2026-11-18T07:30:00Z: Commit df02d05344: Use the request culture for dates (E5)
- 2026-11-18T07:58:00Z: Log records mention a deployment or release (E3)
- 2026-11-18T08:04:42Z: First error of group: 39 records from delivery: "POST /api/delivery/slot <n> <n>ms" (E1)
- 2026-11-18T08:04:42Z: First error of group: 39 records from delivery: "Unhandled exception while handling POST /api/delivery/slot: System.FormatException: String <str> was not recognized as …" (E2)
- 2026-11-18T08:05:00Z: Incident start (as reported)

## Hypotheses

1. **Code change** (Proposed, score 2.80): Commit df02d05344 changed Delivery.DeliveryDateParser.Parse, which the failing requests' stack frames pass through. The change may have introduced the error.
   - Supporting: E5, E6, E2, E9. Contradicting: none.
   - Supporting: 0.90 (Commit) + 0.40 (Analyzer) + 0.90 (Log) + 0.60 (Log). Contradicting: 0. Score = 2.80.
2. **Release** (Proposed, score 1.40): A deployment or release shortly before the errors changed something besides application code (configuration, dependency versions or infrastructure).
   - Supporting: E3, E1. Contradicting: none.
   - Supporting: 0.50 (Log) + 0.90 (Log). Contradicting: 0. Score = 1.40.
3. **Other change** (Challenged, score 0.50): Commit 342b8cbf75 ("Expose the delivery window length") landed in the window before the incident and may have caused it.
   - Supporting: E7. Contradicting: E6.
   - Supporting: 0.90 (Commit). Contradicting: 0.40 (Analyzer). Score = 0.50.
4. **Outside the repository** (Challenged, score 0.50): The errors originate outside this repository: in a dependency, the runtime, the database or another service.
   - Supporting: E1. Contradicting: E6.
   - Supporting: 0.90 (Log). Contradicting: 0.40 (Analyzer). Score = 0.50.

## Test runs

- suspect df02d05344: dotnet-test Passed (4 passed, 0 failed)
- parent 342b8cbf75: dotnet-test Passed (4 passed, 0 failed)

## Next steps

- Review the diff of df02d05344 for Delivery.DeliveryDateParser.Parse.
- Revert or patch the change in a staging environment and confirm the error stops.
- Add a test that reproduces the failing input if none exists.

## Evidence

| Ref | Type | Title | Source | Reliability | Origin |
|---|---|---|---|---|---|
| E1 | Log | 39 records from delivery: "POST /api/delivery/slot <n> <n>ms" | log_records/924491f0-34aa-404d-be63-396560347979 | 0.90 | Demo |
| E2 | Log | 39 records from delivery: "Unhandled exception while handling POST /api/delivery/slot: System.FormatException: String <str> was not recognized as …" | log_records/48d06a03-2ab2-40ed-a153-50360ce3c907 | 0.90 | Demo |
| E3 | Log | Records mentioning a deployment or release (1) | log_records/6ef59d34-2a11-4130-b746-b48f0d0d781a | 0.50 | Demo |
| E4 | SourceFile | Source of Delivery.DeliveryDateParser.Parse at df02d05344 | local:b05@df02d05344c3b117da6931d33fbce87bc00eabcf:src/Delivery/DeliveryDateParser.cs#L8-L9 | 0.95 | Demo |
| E5 | Commit | Commit df02d05344: Use the request culture for dates | local:b05@df02d05344c3b117da6931d33fbce87bc00eabcf | 0.90 | Demo |
| E6 | Analyzer | Stack frame maps to Delivery.DeliveryDateParser.Parse (src/Delivery/DeliveryDateParser.cs:8) | local:b05@df02d05344c3b117da6931d33fbce87bc00eabcf:src/Delivery/DeliveryDateParser.cs#L8-L9 | 0.40 | Demo |
| E7 | Commit | Commit 342b8cbf75: Expose the delivery window length | local:b05@342b8cbf752b26d7fa573108ab9955823b37ba15 | 0.90 | Demo |
| E8 | Reproduction | Tests pass at df02d05344 and at its parent | test_runs/744601cd-88ca-40fa-a143-0e996be5f58e | 0.70 | Demo |
| E9 | Log | 0 matching error record(s) from delivery in the 24 hours before commit df02d05344 |  | 0.60 | Demo |

## Limitations

- triage: No recorded model run matches this triage input (request key 9723bb5be13d). Replay mode never calls a model, so no model output is available. Record a run in live mode or configure a live model.
- log investigator: Only error and fatal records are grouped. Warnings and slow requests are not analysed as errors.
- metrics investigator: No Prometheus is connected to this project. Connect it on the Integrations page to compare metrics with the incident time.
- deployment investigator: No CI/CD source is connected to this project. Connect GitHub Actions, GitLab CI, Azure Pipelines or Jenkins on the Integrations page.
- code investigator: Line ranges of suspect symbols are taken at the head commit. Later commits can shift lines, so a change detected in an older commit is approximate.
- test runner: Only packages pre-restored in the sandbox image are available; the sandbox has no network.
- analyst critic: Some or all evidence is DEMO DATA from the demo fixtures, not live evidence.
