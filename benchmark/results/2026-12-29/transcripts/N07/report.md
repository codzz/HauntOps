# Incident report: Nightly price import fails (BENCHMARK DATA)

> **DEMO DATA.** This report is built from demo fixtures, not live evidence.

- Severity: High
- Start: 2026-12-20T02:00:00+00:00
- Generated: 2026-12-29T14:52:50.450114Z by HauntOps from stored records. No model wrote this report.

## Summary

Leading hypothesis: code change, proposed, investigative score 2.65. Commit 3efe78af70 changed priceimport.prices.import_prices, which the failing requests' stack frames pass through. The change may have introduced the error.

The investigative score orders hypotheses by the reliability of supporting minus contradicting evidence. It is not a probability.

## What is known

- Commit 3efe78af70: Reformat the price import (E2)
- 6 records from price-import: "Price import failed Traceback (most recent call last): File <str>, line <n>, in import_prices price = float(row[<str>])…" (E1)
- Stack frame maps to priceimport.prices.import_prices (priceimport/prices.py:1) (E4)

## What remains unknown

- Logs from price-import before the commit, to check whether the error already occurred.
- A test run that shows the failure at the commit and its absence before it.
- No affected service was specified on the incident.
- Error records carry no request id, so they cannot be followed across services.
- No log record mentions a deployment or release in the window; the deployment investigator reads CI/CD records.
- Metrics (error rate, latency, saturation) for the affected services.
- Deployment records (CI/CD) for the day before the incident.
- Deployment records are not connected, so it is unknown which of these commits were running at the incident.

## Timeline

- 2026-12-19T15:20:00Z: Commit 3efe78af70: Reformat the price import (E2)
- 2026-12-20T02:00:00Z: Incident start (as reported)
- 2026-12-20T02:00:00Z: First error of group: 6 records from price-import: "Price import failed Traceback (most recent call last): File <str>, line <n>, in import_prices price = float(row[<str>])…" (E1)

## Hypotheses

1. **Code change** (Proposed, score 2.65): Commit 3efe78af70 changed priceimport.prices.import_prices, which the failing requests' stack frames pass through. The change may have introduced the error.
   - Supporting: E2, E4, E1. Contradicting: none.
   - Supporting: 0.90 (Commit) + 0.85 (Analyzer) + 0.90 (Log). Contradicting: 0. Score = 2.65.
2. **Outside the repository** (Rejected, score -0.85): The errors originate outside this repository: in a dependency, the runtime, the database or another service.
   - Supporting: none. Contradicting: E4.
   - Supporting: 0. Contradicting: 0.85 (Analyzer). Score = -0.85.

## Test runs

- suspect 3efe78af70: pytest Passed (1 passed, 0 failed)
- parent 3b43f987c2: pytest Passed (1 passed, 0 failed)

## Next steps

- Review the diff of 3efe78af70 for priceimport.prices.import_prices.
- Revert or patch the change in a staging environment and confirm the error stops.
- Add a test that reproduces the failing input if none exists.

## Evidence

| Ref | Type | Title | Source | Reliability | Origin |
|---|---|---|---|---|---|
| E1 | Log | 6 records from price-import: "Price import failed Traceback (most recent call last): File <str>, line <n>, in import_prices price = float(row[<str>])…" | log_records/ed969b4b-29b3-4bfc-9dba-3cff44352f49 | 0.90 | Demo |
| E2 | Commit | Commit 3efe78af70: Reformat the price import | local:n07@3efe78af70c3f1fbef13820fc7382d5067100500 | 0.90 | Demo |
| E3 | SourceFile | Source of priceimport.prices.import_prices at 3efe78af70 | local:n07@3efe78af70c3f1fbef13820fc7382d5067100500:priceimport/prices.py#L1-L7 | 0.95 | Demo |
| E4 | Analyzer | Stack frame maps to priceimport.prices.import_prices (priceimport/prices.py:1) | local:n07@3efe78af70c3f1fbef13820fc7382d5067100500:priceimport/prices.py#L1-L7 | 0.85 | Demo |
| E5 | Reproduction | Tests pass at 3efe78af70 and at its parent | test_runs/7bef138e-7864-4f5c-aa59-70119502f5b3 | 0.70 | Demo |

## Limitations

- triage: No recorded model run matches this triage input (request key da4690fb5ed0). Replay mode never calls a model, so no model output is available. Record a run in live mode or configure a live model.
- log investigator: Only error and fatal records are grouped. Warnings and slow requests are not analysed as errors.
- metrics investigator: No Prometheus is connected to this project. Connect it on the Integrations page to compare metrics with the incident time.
- deployment investigator: No CI/CD source is connected to this project. Connect GitHub Actions, GitLab CI, Azure Pipelines or Jenkins on the Integrations page.
- code investigator: Line ranges of suspect symbols are taken at the head commit. Later commits can shift lines, so a change detected in an older commit is approximate.
- test runner: Python packages come only from the sandbox's offline package set (docs/sandbox.md); the sandbox has no network.
- analyst critic: Some or all evidence is DEMO DATA from the demo fixtures, not live evidence.
