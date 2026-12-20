# Incident report: Product pages show stock as unavailable (BENCHMARK DATA)

> **DEMO DATA.** This report is built from demo fixtures, not live evidence.

- Severity: High
- Start: 2026-11-17T13:40:00+00:00
- Generated: 2026-12-20T17:43:00.468983Z by HauntOps from stored records. No model wrote this report.

## Summary

Leading hypothesis: release, proposed, investigative score 1.40. A deployment or release shortly before the errors changed something besides application code (configuration, dependency versions or infrastructure).

The investigative score orders hypotheses by the reliability of supporting minus contradicting evidence. It is not a probability.

## What is known

- 198 records from storefront: "GET /products/{sku} <n> <n>ms" (E1)
- Records mentioning a deployment or release (1) (E3)

## What remains unknown

- Deployment records listing what the release contained.
- No affected service was specified on the incident.
- Metrics (error rate, latency, saturation) for the affected services.
- Deployment records (CI/CD) for the day before the incident.
- Deployment records are not connected, so it is unknown which of these commits were running at the incident.
- A test result that reproduces the failure.

## Timeline

- 2026-11-16T15:00:00Z: Commit 42b331815c: Remember recent stock answers (E5)
- 2026-11-17T13:05:00Z: Commit aa222090d4: Tune client settings (E7)
- 2026-11-17T13:35:00Z: Log records mention a deployment or release (E3)
- 2026-11-17T13:37:05Z: First error of group: 198 records from storefront: "GET /products/{sku} <n> <n>ms" (E1)
- 2026-11-17T13:37:05Z: First error of group: 198 records from storefront: "Stock lookup failed Traceback (most recent call last): File <str>, line <n>, in fetch_stock response = httpx.get(f<str>…" (E2)
- 2026-11-17T13:40:00Z: Incident start (as reported)

## Hypotheses

1. **Release** (Proposed, score 1.40): A deployment or release shortly before the errors changed something besides application code (configuration, dependency versions or infrastructure).
   - Supporting: E3, E1. Contradicting: none.
   - Supporting: 0.50 (Log) + 0.90 (Log). Contradicting: 0. Score = 1.40.
2. **Other change** (Challenged, score 0.05): Commit aa222090d4 ("Tune client settings") landed in the window before the incident and may have caused it.
   - Supporting: E7. Contradicting: E6.
   - Supporting: 0.90 (Commit). Contradicting: 0.85 (Analyzer). Score = 0.05.
3. **Other change** (Challenged, score 0.05): Commit 42b331815c ("Remember recent stock answers") landed in the window before the incident and may have caused it.
   - Supporting: E5. Contradicting: E6.
   - Supporting: 0.90 (Commit). Contradicting: 0.85 (Analyzer). Score = 0.05.
4. **Outside the repository** (Challenged, score 0.05): The errors originate outside this repository: in a dependency, the runtime, the database or another service.
   - Supporting: E1. Contradicting: E6.
   - Supporting: 0.90 (Log). Contradicting: 0.85 (Analyzer). Score = 0.05.

## Next steps

- Compare configuration and dependency versions between the previous and the current release.
- Connect deployment records (CI/CD) so release contents can be checked.

## Evidence

| Ref | Type | Title | Source | Reliability | Origin |
|---|---|---|---|---|---|
| E1 | Log | 198 records from storefront: "GET /products/{sku} <n> <n>ms" | log_records/b488b7f6-c74b-4fc4-855f-b1a44cf457d7 | 0.90 | Demo |
| E2 | Log | 198 records from storefront: "Stock lookup failed Traceback (most recent call last): File <str>, line <n>, in fetch_stock response = httpx.get(f<str>…" | log_records/3ffd871a-3ae7-480b-bf9f-a97e370da732 | 0.90 | Demo |
| E3 | Log | Records mentioning a deployment or release (1) | log_records/2c1c9d23-1a70-4d67-a634-300d233c9dea | 0.50 | Demo |
| E4 | SourceFile | Source of stockclient.client.fetch_stock at aa222090d4 | local:p05@aa222090d4f8b3888eba6b105b425b3cd754dcf7:stockclient/client.py#L13-L17 | 0.95 | Demo |
| E5 | Commit | Commit 42b331815c: Remember recent stock answers | local:p05@42b331815c7493b13d1d9724bab3badcb1f56707 | 0.90 | Demo |
| E6 | Analyzer | Stack frame maps to stockclient.client.fetch_stock (stockclient/client.py:13) | local:p05@aa222090d4f8b3888eba6b105b425b3cd754dcf7:stockclient/client.py#L13-L17 | 0.85 | Demo |
| E7 | Commit | Commit aa222090d4: Tune client settings | local:p05@aa222090d4f8b3888eba6b105b425b3cd754dcf7 | 0.90 | Demo |

## Limitations

- triage: No recorded model run matches this triage input (request key 1e536110df17). Replay mode never calls a model, so no model output is available. Record a run in live mode or configure a live model.
- log investigator: Only error and fatal records are grouped. Warnings and slow requests are not analysed as errors.
- metrics investigator: No Prometheus is connected to this project. Connect it on the Integrations page to compare metrics with the incident time.
- deployment investigator: No CI/CD source is connected to this project. Connect GitHub Actions, GitLab CI, Azure Pipelines or Jenkins on the Integrations page.
- code investigator: Line ranges of suspect symbols are taken at the head commit. Later commits can shift lines, so a change detected in an older commit is approximate.
- test runner: The code investigator found no commit in the window that changed a symbol named by the stack frames.
- analyst critic: Some or all evidence is DEMO DATA from the demo fixtures, not live evidence.
- analyst critic: Tests were not run: No tests were run: there is no suspect commit to test.
