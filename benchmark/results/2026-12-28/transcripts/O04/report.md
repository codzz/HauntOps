# Incident report: Invoices are not saved (BENCHMARK DATA)

> **DEMO DATA.** This report is built from demo fixtures, not live evidence.

- Severity: High
- Start: 2026-12-04T15:40:00+00:00
- Generated: 2026-12-28T16:21:39.615465Z by HauntOps from stored records. No model wrote this report.

## Summary

Leading hypothesis: code change, proposed, investigative score 3.15. Commit a0d09b73b0 changed Invoices.InvoiceStore.Upload, which the failing requests' stack frames pass through. The change may have introduced the error.

The investigative score orders hypotheses by the reliability of supporting minus contradicting evidence. It is not a probability.

## What is known

- Commit a0d09b73b0: Name invoice files by date and number (E4)
- 153 records from invoices: "Unhandled exception while handling POST /invoices/{number}/pdf: Amazon.S3.AmazonS3Exception: Access Denied (Service: S3…" (E1)
- Stack frame maps to Invoices.InvoiceStore.Upload (src/Invoices/InvoiceStore.cs:12) (E5)
- 0 matching error record(s) from invoices in the 24 hours before commit a0d09b73b0 (E7)

## What remains unknown

- A test run that shows the failure at the commit and its absence before it.
- No affected service was specified on the incident.
- The incident description is very short.
- No log record mentions a deployment or release in the window; the deployment investigator reads CI/CD records.
- Metrics (error rate, latency, saturation) for the affected services.
- Deployment records (CI/CD) for the day before the incident.
- Deployment records are not connected, so it is unknown which of these commits were running at the incident.

## Timeline

- 2026-12-04T14:20:00Z: Commit a0d09b73b0: Name invoice files by date and number (E4)
- 2026-12-04T15:39:25Z: First error of group: 153 records from invoices: "Unhandled exception while handling POST /invoices/{number}/pdf: Amazon.S3.AmazonS3Exception: Access Denied (Service: S3…" (E1)
- 2026-12-04T15:39:25Z: First error of group: 153 records from invoices: "POST /invoices/{number}/pdf <n> <n>ms" (E2)
- 2026-12-04T15:40:00Z: Incident start (as reported)

## Hypotheses

1. **Code change** (Proposed, score 3.15): Commit a0d09b73b0 changed Invoices.InvoiceStore.Upload, which the failing requests' stack frames pass through. The change may have introduced the error.
   - Supporting: E4, E5, E1, E7. Contradicting: none.
   - Supporting: 0.90 (Commit) + 0.75 (Analyzer) + 0.90 (Log) + 0.60 (Log). Contradicting: 0. Score = 3.15.
2. **Outside the repository** (Challenged, score 0.15): The errors originate outside this repository: in a dependency, the runtime, the database or another service.
   - Supporting: E2. Contradicting: E5.
   - Supporting: 0.90 (Log). Contradicting: 0.75 (Analyzer). Score = 0.15.

## Test runs

- suspect a0d09b73b0: dotnet-test Passed (1 passed, 0 failed)
- parent 5621322f55: dotnet-test Passed (1 passed, 0 failed)

## Next steps

- Review the diff of a0d09b73b0 for Invoices.InvoiceStore.Upload.
- Revert or patch the change in a staging environment and confirm the error stops.
- Add a test that reproduces the failing input if none exists.

## Evidence

| Ref | Type | Title | Source | Reliability | Origin |
|---|---|---|---|---|---|
| E1 | Log | 153 records from invoices: "Unhandled exception while handling POST /invoices/{number}/pdf: Amazon.S3.AmazonS3Exception: Access Denied (Service: S3…" | log_records/81f19aef-c993-4e7f-a70d-4450280b2e3d | 0.90 | Demo |
| E2 | Log | 153 records from invoices: "POST /invoices/{number}/pdf <n> <n>ms" | log_records/1ebbcbe0-f900-48f4-9c50-276233ada47e | 0.90 | Demo |
| E3 | SourceFile | Source of Invoices.InvoiceStore.Upload at a0d09b73b0 | local:o04@a0d09b73b04f1e2377d39646e13818cdb5845016:src/Invoices/InvoiceStore.cs#L12-L17 | 0.95 | Demo |
| E4 | Commit | Commit a0d09b73b0: Name invoice files by date and number | local:o04@a0d09b73b04f1e2377d39646e13818cdb5845016 | 0.90 | Demo |
| E5 | Analyzer | Stack frame maps to Invoices.InvoiceStore.Upload (src/Invoices/InvoiceStore.cs:12) | local:o04@a0d09b73b04f1e2377d39646e13818cdb5845016:src/Invoices/InvoiceStore.cs#L12-L17 | 0.75 | Demo |
| E6 | Reproduction | Tests pass at a0d09b73b0 and at its parent | test_runs/6fb4a417-dd9c-4e0e-a255-18c3b31bc6e3 | 0.70 | Demo |
| E7 | Log | 0 matching error record(s) from invoices in the 24 hours before commit a0d09b73b0 |  | 0.60 | Demo |

## Limitations

- triage: No recorded model run matches this triage input (request key 4db6ee20fab2). Replay mode never calls a model, so no model output is available. Record a run in live mode or configure a live model.
- log investigator: Only error and fatal records are grouped. Warnings and slow requests are not analysed as errors.
- metrics investigator: No Prometheus is connected to this project. Connect it on the Integrations page to compare metrics with the incident time.
- deployment investigator: No CI/CD source is connected to this project. Connect GitHub Actions, GitLab CI, Azure Pipelines or Jenkins on the Integrations page.
- code investigator: Line ranges of suspect symbols are taken at the head commit. Later commits can shift lines, so a change detected in an older commit is approximate.
- test runner: Only packages pre-restored in the sandbox image are available; the sandbox has no network.
- analyst critic: Some or all evidence is DEMO DATA from the demo fixtures, not live evidence.
