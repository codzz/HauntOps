# Incident report: Report exports fail (BENCHMARK DATA)

> **DEMO DATA.** This report is built from demo fixtures, not live evidence.

- Severity: Medium
- Start: 2026-12-24T17:00:00+00:00
- Generated: 2026-12-29T14:52:31.251643Z by HauntOps from stored records. No model wrote this report.

## Summary

Leading hypothesis: outside the repository, challenged, investigative score 0.30. The errors originate outside this repository: another system refused access. The log says: "Unhandled exception while handling POST /exports: Amazon.S3.AmazonS3Exception: Access Denied (Service: S3, Status: 403, Error code: AccessDenied)".

The investigative score orders hypotheses by the reliability of supporting minus contradicting evidence. It is not a probability.

## What is known

- 112 records from exports: "Unhandled exception while handling POST /exports: Amazon.S3.AmazonS3Exception: Access Denied (Service: S3, Status: <n>,…" (E1)
- 112 records from exports: "POST /exports <n> <n>ms" (E2)

## What remains unknown

- No affected service was specified on the incident.
- No log record mentions a deployment or release in the window; the deployment investigator reads CI/CD records.
- Metrics (error rate, latency, saturation) for the affected services.
- Deployment records (CI/CD) for the day before the incident.
- Deployment records are not connected, so it is unknown which of these commits were running at the incident.
- A test result that reproduces the failure.

## Timeline

- 2026-12-24T15:20:00Z: Commit 88d7ff3bfb: Group exports by year (E6)
- 2026-12-24T16:10:00Z: Commit bbfc02d8d8: Explain how exports are replaced (E7)
- 2026-12-24T16:59:00Z: First error of group: 112 records from exports: "Unhandled exception while handling POST /exports: Amazon.S3.AmazonS3Exception: Access Denied (Service: S3, Status: <n>,…" (E1)
- 2026-12-24T16:59:00Z: First error of group: 112 records from exports: "POST /exports <n> <n>ms" (E2)
- 2026-12-24T17:00:00Z: Incident start (as reported)

## Hypotheses

1. **Outside the repository** (Challenged, score 0.30): The errors originate outside this repository: another system refused access. The log says: "Unhandled exception while handling POST /exports: Amazon.S3.AmazonS3Exception: Access Denied (Service: S3, Status: 403, Error code: AccessDenied)".
   - Supporting: E1, E2. Contradicting: E4, E5.
   - Supporting: 0.90 (Log) + 0.90 (Log). Contradicting: 0.75 (Analyzer) + 0.75 (Analyzer). Score = 0.30.
2. **Other change** (Rejected, score -0.60): Commit bbfc02d8d8 ("Explain how exports are replaced") landed in the window before the incident and may have caused it.
   - Supporting: E7. Contradicting: E4, E5.
   - Supporting: 0.90 (Commit). Contradicting: 0.75 (Analyzer) + 0.75 (Analyzer). Score = -0.60.
3. **Other change** (Rejected, score -0.60): Commit 88d7ff3bfb ("Group exports by year") landed in the window before the incident and may have caused it.
   - Supporting: E6. Contradicting: E4, E5.
   - Supporting: 0.90 (Commit). Contradicting: 0.75 (Analyzer) + 0.75 (Analyzer). Score = -0.60.

## Next steps

- Check the health and recent changes of the services and dependencies the failing requests call.

## Evidence

| Ref | Type | Title | Source | Reliability | Origin |
|---|---|---|---|---|---|
| E1 | Log | 112 records from exports: "Unhandled exception while handling POST /exports: Amazon.S3.AmazonS3Exception: Access Denied (Service: S3, Status: <n>,…" | log_records/16bb25f8-6466-4b34-8f08-634355f2cdc0 | 0.90 | Demo |
| E2 | Log | 112 records from exports: "POST /exports <n> <n>ms" | log_records/f03d6104-594b-4301-96e8-a53db9f3f2f0 | 0.90 | Demo |
| E3 | SourceFile | Source of Exports.ExportStore.Save at bbfc02d8d8 | local:m03@bbfc02d8d84e0f03e68a42b317cae5fa0b4357fa:src/Exports/ExportStore.cs#L11-L11 | 0.95 | Demo |
| E4 | Analyzer | Stack frame maps to Exports.ExportJob.Run (src/Exports/ExportStore.cs:16) | local:m03@bbfc02d8d84e0f03e68a42b317cae5fa0b4357fa:src/Exports/ExportStore.cs#L16-L21 | 0.75 | Demo |
| E5 | Analyzer | Stack frame maps to Exports.ExportStore.Save (src/Exports/ExportStore.cs:11) | local:m03@bbfc02d8d84e0f03e68a42b317cae5fa0b4357fa:src/Exports/ExportStore.cs#L11-L11 | 0.75 | Demo |
| E6 | Commit | Commit 88d7ff3bfb: Group exports by year | local:m03@88d7ff3bfb8a39ce075eb3e4958c741c559e7c9e | 0.90 | Demo |
| E7 | Commit | Commit bbfc02d8d8: Explain how exports are replaced | local:m03@bbfc02d8d84e0f03e68a42b317cae5fa0b4357fa | 0.90 | Demo |
| E8 | SourceFile | Source of Exports.ExportJob.Run at bbfc02d8d8 | local:m03@bbfc02d8d84e0f03e68a42b317cae5fa0b4357fa:src/Exports/ExportStore.cs#L16-L21 | 0.95 | Demo |

## Limitations

- triage: No recorded model run matches this triage input (request key 300ea9b4a434). Replay mode never calls a model, so no model output is available. Record a run in live mode or configure a live model.
- log investigator: Only error and fatal records are grouped. Warnings and slow requests are not analysed as errors.
- metrics investigator: No Prometheus is connected to this project. Connect it on the Integrations page to compare metrics with the incident time.
- deployment investigator: No CI/CD source is connected to this project. Connect GitHub Actions, GitLab CI, Azure Pipelines or Jenkins on the Integrations page.
- code investigator: Line ranges of suspect symbols are taken at the head commit. Later commits can shift lines, so a change detected in an older commit is approximate.
- test runner: The code investigator found no commit in the window that changed a symbol named by the stack frames.
- analyst critic: Some or all evidence is DEMO DATA from the demo fixtures, not live evidence.
- analyst critic: Tests were not run: No tests were run: there is no suspect commit to test.
