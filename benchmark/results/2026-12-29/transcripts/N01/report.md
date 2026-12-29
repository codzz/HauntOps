# Incident report: Delivery text messages are not sent (BENCHMARK DATA)

> **DEMO DATA.** This report is built from demo fixtures, not live evidence.

- Severity: High
- Start: 2026-12-14T13:05:00+00:00
- Generated: 2026-12-29T14:52:31.602342Z by HauntOps from stored records. No model wrote this report.

## Summary

Leading hypothesis: other change, challenged, investigative score 0.05. Commit a08975095a ("Friendlier delivery texts") landed in the window before the incident and may have caused it.

The investigative score orders hypotheses by the reliability of supporting minus contradicting evidence. It is not a probability.

## What is known

- Commit a08975095a: Friendlier delivery texts (E5)

## What remains unknown

- Which services are affected (no error group names one).
- No affected service was specified on the incident.
- No log record mentions a deployment or release in the window; the deployment investigator reads CI/CD records.
- Metrics (error rate, latency, saturation) for the affected services.
- Deployment records (CI/CD) for the day before the incident.
- Deployment records are not connected, so it is unknown which of these commits were running at the incident.
- A test result that reproduces the failure.

## Timeline

- 2026-12-14T11:20:00Z: Commit a08975095a: Friendlier delivery texts (E5)
- 2026-12-14T13:04:12Z: First error of group: 168 records from texts: "POST /texts <n> <n>ms" (E1)
- 2026-12-14T13:04:12Z: First error of group: 168 records from texts: "Text message failed Traceback (most recent call last): File <str>, line <n>, in send_sms raise SmsError( texts.sms.SmsE…" (E2)
- 2026-12-14T13:05:00Z: Incident start (as reported)

## Hypotheses

1. **Other change** (Challenged, score 0.05): Commit a08975095a ("Friendlier delivery texts") landed in the window before the incident and may have caused it.
   - Supporting: E5. Contradicting: E3.
   - Supporting: 0.90 (Commit). Contradicting: 0.85 (Analyzer). Score = 0.05.
2. **Outside the repository** (Challenged, score 0.05): The errors originate outside this repository: in a dependency, the runtime, the database or another service.
   - Supporting: E1. Contradicting: E3.
   - Supporting: 0.90 (Log). Contradicting: 0.85 (Analyzer). Score = 0.05.

## Next steps

- Check whether code changed by a08975095a runs in the failing requests.

## Evidence

| Ref | Type | Title | Source | Reliability | Origin |
|---|---|---|---|---|---|
| E1 | Log | 168 records from texts: "POST /texts <n> <n>ms" | log_records/6e000823-a765-49cf-9e05-fca21f641d8d | 0.90 | Demo |
| E2 | Log | 168 records from texts: "Text message failed Traceback (most recent call last): File <str>, line <n>, in send_sms raise SmsError( texts.sms.SmsE…" | log_records/9226fba4-901d-4090-9c7c-d88d7f895e34 | 0.90 | Demo |
| E3 | Analyzer | Stack frame maps to texts.sms.send_sms (texts/sms.py:8) | local:n01@a08975095a8cce0e61a337a4f56830db8294232d:texts/sms.py#L8-L12 | 0.85 | Demo |
| E4 | SourceFile | Source of texts.sms.send_sms at a08975095a | local:n01@a08975095a8cce0e61a337a4f56830db8294232d:texts/sms.py#L8-L12 | 0.95 | Demo |
| E5 | Commit | Commit a08975095a: Friendlier delivery texts | local:n01@a08975095a8cce0e61a337a4f56830db8294232d | 0.90 | Demo |

## Limitations

- triage: No recorded model run matches this triage input (request key d7bc6a7b0fda). Replay mode never calls a model, so no model output is available. Record a run in live mode or configure a live model.
- log investigator: Only error and fatal records are grouped. Warnings and slow requests are not analysed as errors.
- metrics investigator: No Prometheus is connected to this project. Connect it on the Integrations page to compare metrics with the incident time.
- deployment investigator: No CI/CD source is connected to this project. Connect GitHub Actions, GitLab CI, Azure Pipelines or Jenkins on the Integrations page.
- code investigator: Line ranges of suspect symbols are taken at the head commit. Later commits can shift lines, so a change detected in an older commit is approximate.
- test runner: The code investigator found no commit in the window that changed a symbol named by the stack frames.
- analyst critic: Some or all evidence is DEMO DATA from the demo fixtures, not live evidence.
- analyst critic: Tests were not run: No tests were run: there is no suspect commit to test.
