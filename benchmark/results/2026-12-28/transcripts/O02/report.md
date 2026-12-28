# Incident report: Stock levels stopped updating (BENCHMARK DATA)

> **DEMO DATA.** This report is built from demo fixtures, not live evidence.

- Severity: High
- Start: 2026-12-02T07:30:00+00:00
- Generated: 2026-12-28T16:21:25.094023Z by HauntOps from stored records. No model wrote this report.

## Summary

Leading hypothesis: code change, proposed, investigative score 3.25. Commit e412fab5e5 changed stocksync.sync.sync_stock, which the failing requests' stack frames pass through. The change may have introduced the error.

The investigative score orders hypotheses by the reliability of supporting minus contradicting evidence. It is not a probability.

## What is known

- Commit e412fab5e5: Ask for each SKU once (E5)
- 62 records from stock-sync: "Stock sync failed Traceback (most recent call last): File <str>, line <n>, in sync_stock raise SupplierError(f<str>) st…" (E1)
- Stack frame maps to stocksync.sync.sync_stock (stocksync/sync.py:8) (E4)
- 0 matching error record(s) from stock-sync in the 24 hours before commit e412fab5e5 (E7)

## What remains unknown

- A test run that shows the failure at the commit and its absence before it.
- No affected service was specified on the incident.
- No log record mentions a deployment or release in the window; the deployment investigator reads CI/CD records.
- Metrics (error rate, latency, saturation) for the affected services.
- Deployment records (CI/CD) for the day before the incident.
- Deployment records are not connected, so it is unknown which of these commits were running at the incident.

## Timeline

- 2026-12-02T06:10:00Z: Commit e412fab5e5: Ask for each SKU once (E5)
- 2026-12-02T07:28:17Z: First error of group: 62 records from stock-sync: "Stock sync failed Traceback (most recent call last): File <str>, line <n>, in sync_stock raise SupplierError(f<str>) st…" (E1)
- 2026-12-02T07:28:17Z: First error of group: 62 records from stock-sync: "POST /sync <n> <n>ms" (E2)
- 2026-12-02T07:30:00Z: Incident start (as reported)

## Hypotheses

1. **Code change** (Proposed, score 3.25): Commit e412fab5e5 changed stocksync.sync.sync_stock, which the failing requests' stack frames pass through. The change may have introduced the error.
   - Supporting: E5, E4, E1, E7. Contradicting: none.
   - Supporting: 0.90 (Commit) + 0.85 (Analyzer) + 0.90 (Log) + 0.60 (Log). Contradicting: 0. Score = 3.25.
2. **Outside the repository** (Challenged, score 0.05): The errors originate outside this repository: in a dependency, the runtime, the database or another service.
   - Supporting: E2. Contradicting: E4.
   - Supporting: 0.90 (Log). Contradicting: 0.85 (Analyzer). Score = 0.05.

## Test runs

- suspect e412fab5e5: pytest Passed (1 passed, 0 failed)
- parent e0d136924f: pytest Passed (1 passed, 0 failed)

## Next steps

- Review the diff of e412fab5e5 for stocksync.sync.sync_stock.
- Revert or patch the change in a staging environment and confirm the error stops.
- Add a test that reproduces the failing input if none exists.

## Evidence

| Ref | Type | Title | Source | Reliability | Origin |
|---|---|---|---|---|---|
| E1 | Log | 62 records from stock-sync: "Stock sync failed Traceback (most recent call last): File <str>, line <n>, in sync_stock raise SupplierError(f<str>) st…" | log_records/4b3d08a2-bc44-44be-b1d3-08cc8b5d0f97 | 0.90 | Demo |
| E2 | Log | 62 records from stock-sync: "POST /sync <n> <n>ms" | log_records/a5d16ef2-cf55-4d73-aa03-6097ea8286b0 | 0.90 | Demo |
| E3 | SourceFile | Source of stocksync.sync.sync_stock at e412fab5e5 | local:o02@e412fab5e5773194872cf1cb50eedd163d69d17e:stocksync/sync.py#L8-L15 | 0.95 | Demo |
| E4 | Analyzer | Stack frame maps to stocksync.sync.sync_stock (stocksync/sync.py:8) | local:o02@e412fab5e5773194872cf1cb50eedd163d69d17e:stocksync/sync.py#L8-L15 | 0.85 | Demo |
| E5 | Commit | Commit e412fab5e5: Ask for each SKU once | local:o02@e412fab5e5773194872cf1cb50eedd163d69d17e | 0.90 | Demo |
| E6 | Reproduction | Tests pass at e412fab5e5 and at its parent | test_runs/c5e5bdfe-dfa5-4609-a514-3cf8163fce87 | 0.70 | Demo |
| E7 | Log | 0 matching error record(s) from stock-sync in the 24 hours before commit e412fab5e5 |  | 0.60 | Demo |

## Limitations

- triage: No recorded model run matches this triage input (request key 653d73acc252). Replay mode never calls a model, so no model output is available. Record a run in live mode or configure a live model.
- log investigator: Only error and fatal records are grouped. Warnings and slow requests are not analysed as errors.
- metrics investigator: No Prometheus is connected to this project. Connect it on the Integrations page to compare metrics with the incident time.
- deployment investigator: No CI/CD source is connected to this project. Connect GitHub Actions, GitLab CI, Azure Pipelines or Jenkins on the Integrations page.
- code investigator: Line ranges of suspect symbols are taken at the head commit. Later commits can shift lines, so a change detected in an older commit is approximate.
- test runner: Python packages come only from the sandbox's offline package set (docs/sandbox.md); the sandbox has no network.
- analyst critic: Some or all evidence is DEMO DATA from the demo fixtures, not live evidence.
