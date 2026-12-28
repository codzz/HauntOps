# Incident report: Quotes fail for every product (BENCHMARK DATA)

> **DEMO DATA.** This report is built from demo fixtures, not live evidence.

- Severity: Critical
- Start: 2026-12-10T09:50:00+00:00
- Generated: 2026-12-28T16:20:54.273113Z by HauntOps from stored records. No model wrote this report.

## Summary

Leading hypothesis: release, proposed, investigative score 1.40. A deployment or release shortly before the errors changed something besides application code (configuration, dependency versions or infrastructure).

The investigative score orders hypotheses by the reliability of supporting minus contradicting evidence. It is not a probability.

## What is known

- 255 records from quotes: "Quote failed Traceback (most recent call last): File <str>, line <n>, in fetch_price response = httpx.get(f<str>, timeo…" (E1)
- Records mentioning a deployment or release (1) (E2)

## What remains unknown

- Deployment records listing what the release contained.
- No affected service was specified on the incident.
- The incident description is very short.
- Metrics (error rate, latency, saturation) for the affected services.
- Deployment records (CI/CD) for the day before the incident.
- Deployment records are not connected, so it is unknown which of these commits were running at the incident.
- A test result that reproduces the failure.

## Timeline

- 2026-12-10T09:20:00Z: Commit e4d44cb4a4: Read service ports from settings (E4)
- 2026-12-10T09:30:00Z: Log records mention a deployment or release (E2)
- 2026-12-10T09:49:20Z: First error of group: 255 records from quotes: "Quote failed Traceback (most recent call last): File <str>, line <n>, in fetch_price response = httpx.get(f<str>, timeo…" (E1)
- 2026-12-10T09:49:20Z: First error of group: 255 records from quotes: "POST /quotes <n> <n>ms" (E3)
- 2026-12-10T09:50:00Z: Incident start (as reported)

## Hypotheses

1. **Release** (Proposed, score 1.40): A deployment or release shortly before the errors changed something besides application code (configuration, dependency versions or infrastructure).
   - Supporting: E2, E1. Contradicting: none.
   - Supporting: 0.50 (Log) + 0.90 (Log). Contradicting: 0. Score = 1.40.
2. **Outside the repository** (Challenged, score 0.95): The errors originate outside this repository: a network connection was refused. The log says: "httpx.ConnectError: [Errno 111] Connection refused".
   - Supporting: E1, E3. Contradicting: E5.
   - Supporting: 0.90 (Log) + 0.90 (Log). Contradicting: 0.85 (Analyzer). Score = 0.95.
3. **Other change** (Challenged, score 0.05): Commit e4d44cb4a4 ("Read service ports from settings") landed in the window before the incident and may have caused it.
   - Supporting: E4. Contradicting: E5.
   - Supporting: 0.90 (Commit). Contradicting: 0.85 (Analyzer). Score = 0.05.

## Next steps

- Compare configuration and dependency versions between the previous and the current release.
- Connect deployment records (CI/CD) so release contents can be checked.

## Evidence

| Ref | Type | Title | Source | Reliability | Origin |
|---|---|---|---|---|---|
| E1 | Log | 255 records from quotes: "Quote failed Traceback (most recent call last): File <str>, line <n>, in fetch_price response = httpx.get(f<str>, timeo…" | log_records/ecc3ef47-3b46-4073-be81-933ddc0fb906 | 0.90 | Demo |
| E2 | Log | Records mentioning a deployment or release (1) | log_records/80e45d1e-abea-457f-afd0-d3a368167229 | 0.50 | Demo |
| E3 | Log | 255 records from quotes: "POST /quotes <n> <n>ms" | log_records/f5205150-c484-4d66-b3d6-23dd1509124b | 0.90 | Demo |
| E4 | Commit | Commit e4d44cb4a4: Read service ports from settings | local:l01@e4d44cb4a467517a426612e7ddbfe1d8a24125cc | 0.90 | Demo |
| E5 | Analyzer | Stack frame maps to quotes.pricing.fetch_price (quotes/pricing.py:6) | local:l01@e4d44cb4a467517a426612e7ddbfe1d8a24125cc:quotes/pricing.py#L6-L9 | 0.85 | Demo |
| E6 | SourceFile | Source of quotes.pricing.fetch_price at e4d44cb4a4 | local:l01@e4d44cb4a467517a426612e7ddbfe1d8a24125cc:quotes/pricing.py#L6-L9 | 0.95 | Demo |

## Limitations

- triage: No recorded model run matches this triage input (request key eb84a7575317). Replay mode never calls a model, so no model output is available. Record a run in live mode or configure a live model.
- log investigator: Only error and fatal records are grouped. Warnings and slow requests are not analysed as errors.
- metrics investigator: No Prometheus is connected to this project. Connect it on the Integrations page to compare metrics with the incident time.
- deployment investigator: No CI/CD source is connected to this project. Connect GitHub Actions, GitLab CI, Azure Pipelines or Jenkins on the Integrations page.
- code investigator: Line ranges of suspect symbols are taken at the head commit. Later commits can shift lines, so a change detected in an older commit is approximate.
- test runner: The code investigator found no commit in the window that changed a symbol named by the stack frames.
- analyst critic: Some or all evidence is DEMO DATA from the demo fixtures, not live evidence.
- analyst critic: Tests were not run: No tests were run: there is no suspect commit to test.
