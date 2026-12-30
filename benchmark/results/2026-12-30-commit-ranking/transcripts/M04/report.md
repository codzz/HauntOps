# Incident report: Stock levels are not updated (BENCHMARK DATA)

> **DEMO DATA.** This report is built from demo fixtures, not live evidence.

- Severity: High
- Start: 2026-12-26T08:05:00+00:00
- Generated: 2026-12-30T04:39:07.959290Z by HauntOps from stored records. No model wrote this report.

## Summary

Leading hypothesis: other change, challenged, investigative score 0.90. Commit 4332925446 ("Tidy service addresses") changed stocklevels.addresses.HOSTS, stocklevels.addresses.address_of, which the failing code calls. It landed in the window before the incident and may have caused it.

The investigative score orders hypotheses by the reliability of supporting minus contradicting evidence. It is not a probability.

## What is known

- Commit 4332925446: Tidy service addresses (E4)

## What remains unknown

- Which services are affected (no error group names one).
- No affected service was specified on the incident.
- No log record mentions a deployment or release in the window; the deployment investigator reads CI/CD records.
- Metrics (error rate, latency, saturation) for the affected services.
- Deployment records (CI/CD) for the day before the incident.
- Deployment records are not connected, so it is unknown which of these commits were running at the incident.
- A test result that reproduces the failure.

## Timeline

- 2026-12-26T06:20:00Z: Commit 4332925446: Tidy service addresses (E4)
- 2026-12-26T07:10:00Z: Commit 5e5caf5102: Say when few are left (E3)
- 2026-12-26T08:04:16Z: First error of group: 112 records from stock-levels: "Stock refresh failed Traceback (most recent call last): File <str>, line <n>, in stock_level return int(response.json()…" (E1)
- 2026-12-26T08:04:16Z: First error of group: 112 records from stock-levels: "POST /refresh <n> <n>ms" (E2)
- 2026-12-26T08:05:00Z: Incident start (as reported)

## Hypotheses

1. **Other change** (Challenged, score 0.90): Commit 4332925446 ("Tidy service addresses") changed stocklevels.addresses.HOSTS, stocklevels.addresses.address_of, which the failing code calls. It landed in the window before the incident and may have caused it.
   - Supporting: E4. Contradicting: none.
   - Supporting: 0.90 (Commit). Contradicting: 0. Score = 0.90.
2. **Other change** (Challenged, score 0.05): Commit 5e5caf5102 ("Say when few are left") landed in the window before the incident and may have caused it.
   - Supporting: E3. Contradicting: E6.
   - Supporting: 0.90 (Commit). Contradicting: 0.85 (Analyzer). Score = 0.05.
3. **Outside the repository** (Challenged, score 0.05): The errors originate outside this repository: in a dependency, the runtime, the database or another service.
   - Supporting: E2. Contradicting: E6.
   - Supporting: 0.90 (Log). Contradicting: 0.85 (Analyzer). Score = 0.05.

## Next steps

- Check whether the failing requests depend on what 4332925446 changed in stocklevels.addresses.HOSTS, stocklevels.addresses.address_of.

## Evidence

| Ref | Type | Title | Source | Reliability | Origin |
|---|---|---|---|---|---|
| E1 | Log | 112 records from stock-levels: "Stock refresh failed Traceback (most recent call last): File <str>, line <n>, in stock_level return int(response.json()…" | log_records/a44f7bf5-1d6c-4b46-8979-d26608ba98cc | 0.90 | Demo |
| E2 | Log | 112 records from stock-levels: "POST /refresh <n> <n>ms" | log_records/9fd5a1b2-391d-4fe3-b362-530f7b252849 | 0.90 | Demo |
| E3 | Commit | Commit 5e5caf5102: Say when few are left | local:m04@5e5caf5102be49d3b471298c66c544a9751710be | 0.90 | Demo |
| E4 | Commit | Commit 4332925446: Tidy service addresses | local:m04@4332925446d3c4127ebef542243f3dd1d76a9c3a | 0.90 | Demo |
| E5 | SourceFile | Source of stocklevels.stock.stock_level at 5e5caf5102 | local:m04@5e5caf5102be49d3b471298c66c544a9751710be:stocklevels/stock.py#L6-L8 | 0.95 | Demo |
| E6 | Analyzer | Stack frame maps to stocklevels.stock.stock_level (stocklevels/stock.py:6) | local:m04@5e5caf5102be49d3b471298c66c544a9751710be:stocklevels/stock.py#L6-L8 | 0.85 | Demo |

## Limitations

- triage: No recorded model run matches this triage input (request key 0d598b76ff73). Replay mode never calls a model, so no model output is available. Record a run in live mode or configure a live model.
- log investigator: Only error and fatal records are grouped. Warnings and slow requests are not analysed as errors.
- metrics investigator: No Prometheus is connected to this project. Connect it on the Integrations page to compare metrics with the incident time.
- deployment investigator: No CI/CD source is connected to this project. Connect GitHub Actions, GitLab CI, Azure Pipelines or Jenkins on the Integrations page.
- code investigator: Line ranges of suspect symbols are taken at the head commit. Later commits can shift lines, so a change detected in an older commit is approximate.
- test runner: The code investigator found no commit in the window that changed a symbol named by the stack frames.
- analyst critic: Some or all evidence is DEMO DATA from the demo fixtures, not live evidence.
- analyst critic: Tests were not run: No tests were run: there is no suspect commit to test.
