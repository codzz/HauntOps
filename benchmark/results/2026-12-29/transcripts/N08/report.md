# Incident report: Receipts are not printed (BENCHMARK DATA)

> **DEMO DATA.** This report is built from demo fixtures, not live evidence.

- Severity: High
- Start: 2026-12-21T10:45:00+00:00
- Generated: 2026-12-29T14:52:50.868217Z by HauntOps from stored records. No model wrote this report.

## Summary

Leading hypothesis: outside the repository, challenged, investigative score 0.30. The errors originate outside this repository: a network connection was refused. The log says: "Unhandled exception while handling POST /receipts: System.Net.Http.HttpRequestException: Connection refused (print.internal:9100)".

The investigative score orders hypotheses by the reliability of supporting minus contradicting evidence. It is not a probability.

## What is known

- 102 records from receipts: "Unhandled exception while handling POST /receipts: System.Net.Http.HttpRequestException: Connection refused (print.inte…" (E1)
- 102 records from receipts: "POST /receipts <n> <n>ms" (E3)

## What remains unknown

- No affected service was specified on the incident.
- No log record mentions a deployment or release in the window; the deployment investigator reads CI/CD records.
- Metrics (error rate, latency, saturation) for the affected services.
- Deployment records (CI/CD) for the day before the incident.
- Deployment records are not connected, so it is unknown which of these commits were running at the incident.
- A test result that reproduces the failure.

## Timeline

- 2026-12-21T08:45:02Z: First error of group: 1360 records from receipts: "Unhandled exception while handling POST /receipts/email: System.FormatException: The e-mail address has no @ sign. at R…" (E2)
- 2026-12-21T09:05:00Z: Commit 719e6a7ff8: Explain the address check (E4)
- 2026-12-21T10:44:15Z: First error of group: 102 records from receipts: "Unhandled exception while handling POST /receipts: System.Net.Http.HttpRequestException: Connection refused (print.inte…" (E1)
- 2026-12-21T10:44:15Z: First error of group: 102 records from receipts: "POST /receipts <n> <n>ms" (E3)
- 2026-12-21T10:45:00Z: Incident start (as reported)

## Hypotheses

1. **Outside the repository** (Challenged, score 0.30): The errors originate outside this repository: a network connection was refused. The log says: "Unhandled exception while handling POST /receipts: System.Net.Http.HttpRequestException: Connection refused (print.internal:9100)".
   - Supporting: E1, E3. Contradicting: E6, E8.
   - Supporting: 0.90 (Log) + 0.90 (Log). Contradicting: 0.75 (Analyzer) + 0.75 (Analyzer). Score = 0.30.
2. **Other change** (Rejected, score -0.60): Commit 719e6a7ff8 ("Explain the address check") landed in the window before the incident and may have caused it.
   - Supporting: E4. Contradicting: E6, E8.
   - Supporting: 0.90 (Commit). Contradicting: 0.75 (Analyzer) + 0.75 (Analyzer). Score = -0.60.

## Next steps

- Check the health and recent changes of the services and dependencies the failing requests call.

## Evidence

| Ref | Type | Title | Source | Reliability | Origin |
|---|---|---|---|---|---|
| E1 | Log | 102 records from receipts: "Unhandled exception while handling POST /receipts: System.Net.Http.HttpRequestException: Connection refused (print.inte…" | log_records/18bc7a0b-a561-4552-99fd-d06aadd2f94a | 0.90 | Demo |
| E2 | Log | 1360 records from receipts: "Unhandled exception while handling POST /receipts/email: System.FormatException: The e-mail address has no @ sign. at R…" | log_records/ae7d2e01-1280-449d-a7ab-5921bc99a216 | 0.90 | Demo |
| E3 | Log | 102 records from receipts: "POST /receipts <n> <n>ms" | log_records/5d222c9e-3d3a-4ab7-918f-5e84c483d344 | 0.90 | Demo |
| E4 | Commit | Commit 719e6a7ff8: Explain the address check | local:n08@719e6a7ff8f5287923f50624524ee0b099b4af32 | 0.90 | Demo |
| E5 | SourceFile | Source of Receipts.ReceiptPrinter.Print at 719e6a7ff8 | local:n08@719e6a7ff8f5287923f50624524ee0b099b4af32:src/Receipts/ReceiptPrinter.cs#L10-L11 | 0.95 | Demo |
| E6 | Analyzer | Stack frame maps to Receipts.EmailCheck.Require (src/Receipts/EmailCheck.cs:6) | local:n08@719e6a7ff8f5287923f50624524ee0b099b4af32:src/Receipts/EmailCheck.cs#L6-L9 | 0.75 | Demo |
| E7 | SourceFile | Source of Receipts.EmailCheck.Require at 719e6a7ff8 | local:n08@719e6a7ff8f5287923f50624524ee0b099b4af32:src/Receipts/EmailCheck.cs#L6-L9 | 0.95 | Demo |
| E8 | Analyzer | Stack frame maps to Receipts.ReceiptPrinter.Print (src/Receipts/ReceiptPrinter.cs:10) | local:n08@719e6a7ff8f5287923f50624524ee0b099b4af32:src/Receipts/ReceiptPrinter.cs#L10-L11 | 0.75 | Demo |

## Limitations

- triage: No recorded model run matches this triage input (request key e5cba1963afa). Replay mode never calls a model, so no model output is available. Record a run in live mode or configure a live model.
- log investigator: Only error and fatal records are grouped. Warnings and slow requests are not analysed as errors.
- log investigator: Error records are present from the start of the window, so there is no earlier baseline to compare against.
- metrics investigator: No Prometheus is connected to this project. Connect it on the Integrations page to compare metrics with the incident time.
- deployment investigator: No CI/CD source is connected to this project. Connect GitHub Actions, GitLab CI, Azure Pipelines or Jenkins on the Integrations page.
- code investigator: Line ranges of suspect symbols are taken at the head commit. Later commits can shift lines, so a change detected in an older commit is approximate.
- test runner: The code investigator found no commit in the window that changed a symbol named by the stack frames.
- analyst critic: Some or all evidence is DEMO DATA from the demo fixtures, not live evidence.
- analyst critic: Tests were not run: No tests were run: there is no suspect commit to test.
