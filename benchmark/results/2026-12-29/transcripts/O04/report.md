# Incident report: Invoices are not saved (BENCHMARK DATA)

> **DEMO DATA.** This report is built from demo fixtures, not live evidence.

- Severity: High
- Start: 2026-12-04T15:40:00+00:00
- Generated: 2026-12-29T14:52:57.941454Z by HauntOps from stored records. No model wrote this report.

## Summary

Leading hypothesis: outside the repository, challenged, investigative score 1.05. The errors originate outside this repository: another system refused access. The log says: "Unhandled exception while handling POST /invoices/{number}/pdf: Amazon.S3.AmazonS3Exception: Access Denied (Service: S3, Status: 403, Error code: AccessDenied)".

The investigative score orders hypotheses by the reliability of supporting minus contradicting evidence. It is not a probability.

## What is known

- 153 records from invoices: "Unhandled exception while handling POST /invoices/{number}/pdf: Amazon.S3.AmazonS3Exception: Access Denied (Service: S3…" (E1)
- 153 records from invoices: "POST /invoices/{number}/pdf <n> <n>ms" (E2)

## What remains unknown

- No affected service was specified on the incident.
- The incident description is very short.
- No log record mentions a deployment or release in the window; the deployment investigator reads CI/CD records.
- Metrics (error rate, latency, saturation) for the affected services.
- Deployment records (CI/CD) for the day before the incident.
- Deployment records are not connected, so it is unknown which of these commits were running at the incident.
- A test result that reproduces the failure.

## Timeline

- 2026-12-04T14:20:00Z: Commit a0d09b73b0: Name invoice files by date and number (E4)
- 2026-12-04T15:39:25Z: First error of group: 153 records from invoices: "Unhandled exception while handling POST /invoices/{number}/pdf: Amazon.S3.AmazonS3Exception: Access Denied (Service: S3…" (E1)
- 2026-12-04T15:39:25Z: First error of group: 153 records from invoices: "POST /invoices/{number}/pdf <n> <n>ms" (E2)
- 2026-12-04T15:40:00Z: Incident start (as reported)

## Hypotheses

1. **Outside the repository** (Challenged, score 1.05): The errors originate outside this repository: another system refused access. The log says: "Unhandled exception while handling POST /invoices/{number}/pdf: Amazon.S3.AmazonS3Exception: Access Denied (Service: S3, Status: 403, Error code: AccessDenied)".
   - Supporting: E1, E2. Contradicting: E5.
   - Supporting: 0.90 (Log) + 0.90 (Log). Contradicting: 0.75 (Analyzer). Score = 1.05.
2. **Other change** (Challenged, score 0.15): Commit a0d09b73b0 ("Name invoice files by date and number") landed in the window before the incident and may have caused it.
   - Supporting: E4. Contradicting: E5.
   - Supporting: 0.90 (Commit). Contradicting: 0.75 (Analyzer). Score = 0.15.

## Next steps

- Check the health and recent changes of the services and dependencies the failing requests call.

## Evidence

| Ref | Type | Title | Source | Reliability | Origin |
|---|---|---|---|---|---|
| E1 | Log | 153 records from invoices: "Unhandled exception while handling POST /invoices/{number}/pdf: Amazon.S3.AmazonS3Exception: Access Denied (Service: S3…" | log_records/88fc58d0-fbf5-432a-ac9d-1facb7c0a8bd | 0.90 | Demo |
| E2 | Log | 153 records from invoices: "POST /invoices/{number}/pdf <n> <n>ms" | log_records/f8c08ecf-2607-43e2-b9b9-0e23b3e58b0a | 0.90 | Demo |
| E3 | SourceFile | Source of Invoices.InvoiceStore.Upload at a0d09b73b0 | local:o04@a0d09b73b04f1e2377d39646e13818cdb5845016:src/Invoices/InvoiceStore.cs#L12-L17 | 0.95 | Demo |
| E4 | Commit | Commit a0d09b73b0: Name invoice files by date and number | local:o04@a0d09b73b04f1e2377d39646e13818cdb5845016 | 0.90 | Demo |
| E5 | Analyzer | Stack frame maps to Invoices.InvoiceStore.Upload (src/Invoices/InvoiceStore.cs:12) | local:o04@a0d09b73b04f1e2377d39646e13818cdb5845016:src/Invoices/InvoiceStore.cs#L12-L17 | 0.75 | Demo |

## Limitations

- triage: No recorded model run matches this triage input (request key 4db6ee20fab2). Replay mode never calls a model, so no model output is available. Record a run in live mode or configure a live model.
- log investigator: Only error and fatal records are grouped. Warnings and slow requests are not analysed as errors.
- metrics investigator: No Prometheus is connected to this project. Connect it on the Integrations page to compare metrics with the incident time.
- deployment investigator: No CI/CD source is connected to this project. Connect GitHub Actions, GitLab CI, Azure Pipelines or Jenkins on the Integrations page.
- code investigator: Line ranges of suspect symbols are taken at the head commit. Later commits can shift lines, so a change detected in an older commit is approximate.
- test runner: The code investigator found no commit in the window that changed a symbol named by the stack frames.
- analyst critic: Some or all evidence is DEMO DATA from the demo fixtures, not live evidence.
- analyst critic: Tests were not run: No tests were run: there is no suspect commit to test.
