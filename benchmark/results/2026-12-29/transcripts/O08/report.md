# Incident report: Confirmation emails are not sent (BENCHMARK DATA)

> **DEMO DATA.** This report is built from demo fixtures, not live evidence.

- Severity: Medium
- Start: 2026-12-09T11:25:00+00:00
- Generated: 2026-12-29T14:52:58.726856Z by HauntOps from stored records. No model wrote this report.

## Summary

No hypothesis is supported by the available evidence.

The investigative score orders hypotheses by the reliability of supporting minus contradicting evidence. It is not a probability.

## What is known

- Nothing is established by evidence.

## What remains unknown

- No affected service was specified on the incident.
- No log record mentions a deployment or release in the window; the deployment investigator reads CI/CD records.
- Metrics (error rate, latency, saturation) for the affected services.
- Deployment records (CI/CD) for the day before the incident.
- Commit history for the incident window (no repository evidence).
- A test result that reproduces the failure.

## Timeline

- 2026-12-09T09:25:02Z: First error of group: 1020 records from notifications: "Subscriber rejected Traceback (most recent call last): File <str>, line <n>, in check_address raise ValueError(<str>) V…" (E3)
- 2026-12-09T11:24:49Z: First error of group: 102 records from notifications: "POST /emails <n> <n>ms" (E1)
- 2026-12-09T11:24:49Z: First error of group: 102 records from notifications: "Sending failed Traceback (most recent call last): File <str>, line <n>, in send_mail with smtplib.SMTP(host, <n>, timeo…" (E2)
- 2026-12-09T11:25:00Z: Incident start (as reported)

## Hypotheses

1. **Outside the repository** (Rejected, score -0.65): The errors originate outside this repository: a host name could not be resolved. The log says: "socket.gaierror: [Errno -3] Temporary failure in name resolution".
   - Supporting: E2, E1. Contradicting: E4, E5, E6.
   - Supporting: 0.90 (Log) + 0.90 (Log). Contradicting: 0.85 (Analyzer) + 0.85 (Analyzer) + 0.75 (Analyzer). Score = -0.65.

## Next steps

- Connect logs and the repository for the affected services, then investigate again.

## Evidence

| Ref | Type | Title | Source | Reliability | Origin |
|---|---|---|---|---|---|
| E1 | Log | 102 records from notifications: "POST /emails <n> <n>ms" | log_records/ef894a8b-c01d-408d-8e5a-0b5d853cf1dd | 0.90 | Demo |
| E2 | Log | 102 records from notifications: "Sending failed Traceback (most recent call last): File <str>, line <n>, in send_mail with smtplib.SMTP(host, <n>, timeo…" | log_records/58db608e-df32-4219-9d59-a5977b3be313 | 0.90 | Demo |
| E3 | Log | 1020 records from notifications: "Subscriber rejected Traceback (most recent call last): File <str>, line <n>, in check_address raise ValueError(<str>) V…" | log_records/42e9fead-4145-463b-8e3a-ad2e7b77ce99 | 0.90 | Demo |
| E4 | Analyzer | Stack frame maps to notify.mailer.send_mail (notify/mailer.py:4) | local:o08@a37b4a6bf6670be2bf6c8d8ee362a83c2d7b83f5:notify/mailer.py#L4-L6 | 0.85 | Demo |
| E5 | Analyzer | Stack frame maps to notify.signup.check_address (notify/signup.py:1) | local:o08@a37b4a6bf6670be2bf6c8d8ee362a83c2d7b83f5:notify/signup.py#L1-L4 | 0.85 | Demo |
| E6 | Analyzer | Stack frame maps to tests.test_notify.test_mail_goes_to_the_recipient.FakeSmtp.__init__ (tests/test_notify.py:11) | local:o08@a37b4a6bf6670be2bf6c8d8ee362a83c2d7b83f5:tests/test_notify.py#L11-L12 | 0.75 | Demo |
| E7 | SourceFile | Source of tests.test_notify.test_mail_goes_to_the_recipient.FakeSmtp.__init__ at a37b4a6bf6 | local:o08@a37b4a6bf6670be2bf6c8d8ee362a83c2d7b83f5:tests/test_notify.py#L11-L12 | 0.95 | Demo |
| E8 | SourceFile | Source of notify.signup.check_address at a37b4a6bf6 | local:o08@a37b4a6bf6670be2bf6c8d8ee362a83c2d7b83f5:notify/signup.py#L1-L4 | 0.95 | Demo |
| E9 | SourceFile | Source of notify.mailer.send_mail at a37b4a6bf6 | local:o08@a37b4a6bf6670be2bf6c8d8ee362a83c2d7b83f5:notify/mailer.py#L4-L6 | 0.95 | Demo |

## Limitations

- triage: No recorded model run matches this triage input (request key 8cc95d8a80c2). Replay mode never calls a model, so no model output is available. Record a run in live mode or configure a live model.
- log investigator: Only error and fatal records are grouped. Warnings and slow requests are not analysed as errors.
- log investigator: Error records are present from the start of the window, so there is no earlier baseline to compare against.
- metrics investigator: No Prometheus is connected to this project. Connect it on the Integrations page to compare metrics with the incident time.
- deployment investigator: No CI/CD source is connected to this project. Connect GitHub Actions, GitLab CI, Azure Pipelines or Jenkins on the Integrations page.
- code investigator: Line ranges of suspect symbols are taken at the head commit. Later commits can shift lines, so a change detected in an older commit is approximate.
- test runner: The code investigator found no commit in the window that changed a symbol named by the stack frames.
- analyst critic: Some or all evidence is DEMO DATA from the demo fixtures, not live evidence.
- analyst critic: Tests were not run: No tests were run: there is no suspect commit to test.
