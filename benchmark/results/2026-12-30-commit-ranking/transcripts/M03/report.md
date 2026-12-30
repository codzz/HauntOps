# Incident report: Report exports fail (BENCHMARK DATA)

> **DEMO DATA.** This report is built from demo fixtures, not live evidence.

- Severity: Medium
- Start: 2026-12-24T17:00:00+00:00
- Generated: 2026-12-30T04:39:07.787776Z by HauntOps from stored records. No model wrote this report.

## Summary

Leading hypothesis: other change, challenged, investigative score 0.90. Commit 88d7ff3bfb ("Group exports by year") changed Exports.ExportNames.For, which the failing code calls. It landed in the window before the incident and may have caused it.

The investigative score orders hypotheses by the reliability of supporting minus contradicting evidence. It is not a probability.

## What is known

- Commit 88d7ff3bfb: Group exports by year (E6)

## What remains unknown

- Which services are affected (no error group names one).
- No affected service was specified on the incident.
- No log record mentions a deployment or release in the window; the deployment investigator reads CI/CD records.
- Metrics (error rate, latency, saturation) for the affected services.
- Deployment records (CI/CD) for the day before the incident.
- Deployment records are not connected, so it is unknown which of these commits were running at the incident.
- A test result that reproduces the failure.

## Timeline

- 2026-12-24T15:20:00Z: Commit 88d7ff3bfb: Group exports by year (E6)
- 2026-12-24T16:10:00Z: Commit bbfc02d8d8: Explain how exports are replaced (E3)
- 2026-12-24T16:59:00Z: First error of group: 112 records from exports: "POST /exports <n> <n>ms" (E1)
- 2026-12-24T16:59:00Z: First error of group: 112 records from exports: "Unhandled exception while handling POST /exports: Amazon.S3.AmazonS3Exception: Access Denied (Service: S3, Status: <n>,…" (E2)
- 2026-12-24T17:00:00Z: Incident start (as reported)

## Hypotheses

1. **Other change** (Challenged, score 0.90): Commit 88d7ff3bfb ("Group exports by year") changed Exports.ExportNames.For, which the failing code calls. It landed in the window before the incident and may have caused it.
   - Supporting: E6. Contradicting: none.
   - Supporting: 0.90 (Commit). Contradicting: 0. Score = 0.90.
2. **Outside the repository** (Challenged, score 0.30): The errors originate outside this repository: another system refused access. The log says: "Unhandled exception while handling POST /exports: Amazon.S3.AmazonS3Exception: Access Denied (Service: S3, Status: 403, Error code: AccessDenied)".
   - Supporting: E2, E1. Contradicting: E5, E8.
   - Supporting: 0.90 (Log) + 0.90 (Log). Contradicting: 0.75 (Analyzer) + 0.75 (Analyzer). Score = 0.30.

## Next steps

- Check whether the failing requests depend on what 88d7ff3bfb changed in Exports.ExportNames.For.

## Evidence

| Ref | Type | Title | Source | Reliability | Origin |
|---|---|---|---|---|---|
| E1 | Log | 112 records from exports: "POST /exports <n> <n>ms" | log_records/e4f81d67-b907-41c0-92b8-eddda3437056 | 0.90 | Demo |
| E2 | Log | 112 records from exports: "Unhandled exception while handling POST /exports: Amazon.S3.AmazonS3Exception: Access Denied (Service: S3, Status: <n>,…" | log_records/771a3027-b53a-42c5-b428-a9ac38d4a96a | 0.90 | Demo |
| E3 | Commit | Commit bbfc02d8d8: Explain how exports are replaced | local:m03@bbfc02d8d84e0f03e68a42b317cae5fa0b4357fa | 0.90 | Demo |
| E4 | SourceFile | Source of Exports.ExportJob.Run at bbfc02d8d8 | local:m03@bbfc02d8d84e0f03e68a42b317cae5fa0b4357fa:src/Exports/ExportStore.cs#L16-L21 | 0.95 | Demo |
| E5 | Analyzer | Stack frame maps to Exports.ExportJob.Run (src/Exports/ExportStore.cs:16) | local:m03@bbfc02d8d84e0f03e68a42b317cae5fa0b4357fa:src/Exports/ExportStore.cs#L16-L21 | 0.75 | Demo |
| E6 | Commit | Commit 88d7ff3bfb: Group exports by year | local:m03@88d7ff3bfb8a39ce075eb3e4958c741c559e7c9e | 0.90 | Demo |
| E7 | SourceFile | Source of Exports.ExportStore.Save at bbfc02d8d8 | local:m03@bbfc02d8d84e0f03e68a42b317cae5fa0b4357fa:src/Exports/ExportStore.cs#L11-L11 | 0.95 | Demo |
| E8 | Analyzer | Stack frame maps to Exports.ExportStore.Save (src/Exports/ExportStore.cs:11) | local:m03@bbfc02d8d84e0f03e68a42b317cae5fa0b4357fa:src/Exports/ExportStore.cs#L11-L11 | 0.75 | Demo |

## Limitations

- triage: No recorded model run matches this triage input (request key 300ea9b4a434). Replay mode never calls a model, so no model output is available. Record a run in live mode or configure a live model.
- log investigator: Only error and fatal records are grouped. Warnings and slow requests are not analysed as errors.
- metrics investigator: No Prometheus is connected to this project. Connect it on the Integrations page to compare metrics with the incident time.
- deployment investigator: No CI/CD source is connected to this project. Connect GitHub Actions, GitLab CI, Azure Pipelines or Jenkins on the Integrations page.
- code investigator: Line ranges of suspect symbols are taken at the head commit. Later commits can shift lines, so a change detected in an older commit is approximate.
- test runner: The code investigator found no commit in the window that changed a symbol named by the stack frames.
- analyst critic: Some or all evidence is DEMO DATA from the demo fixtures, not live evidence.
- analyst critic: Left out 1 commit(s) that changed only comments or layout, which cannot have caused the incident: bbfc02d8d8.
- analyst critic: Tests were not run: No tests were run: there is no suspect commit to test.
