# Incident report: Orders cannot be routed to a warehouse (BENCHMARK DATA)

> **DEMO DATA.** This report is built from demo fixtures, not live evidence.

- Severity: Critical
- Start: 2026-11-05T11:05:00+00:00
- Generated: 2026-12-20T17:42:56.789530Z by HauntOps from stored records. No model wrote this report.

## Summary

Leading hypothesis: code change, supported, investigative score 4.20. Commit 7140e258ae changed shop.routing.pick_warehouse, which the failing requests' stack frames pass through. The change may have introduced the error.

The investigative score orders hypotheses by the reliability of supporting minus contradicting evidence. It is not a probability.

## What is known

- Tests fail at 7140e258ae and pass at its parent (E8)
- Commit 7140e258ae: Rename region setting (E7)
- 228 records from fulfilment: "Unhandled error on POST /orders/route Traceback (most recent call last): File <str>, line <n>, in pick_warehouse region…" (E2)
- Stack frame maps to shop.routing.pick_warehouse (shop/routing.py:4) (E6)
- 0 matching error record(s) from fulfilment in the 24 hours before commit 7140e258ae (E9)

## What remains unknown

- No affected service was specified on the incident.
- Metrics (error rate, latency, saturation) for the affected services.
- Deployment records (CI/CD) for the day before the incident.
- Deployment records are not connected, so it is unknown which of these commits were running at the incident.

## Timeline

- 2026-11-05T10:20:00Z: Commit 7140e258ae: Rename region setting (E7)
- 2026-11-05T10:45:00Z: Commit 9665e081fb: Name the fallback carrier (E4)
- 2026-11-05T11:01:00Z: Log records mention a deployment or release (E3)
- 2026-11-05T11:03:15Z: First error of group: 228 records from fulfilment: "POST /orders/route <n> <n>ms" (E1)
- 2026-11-05T11:03:15Z: First error of group: 228 records from fulfilment: "Unhandled error on POST /orders/route Traceback (most recent call last): File <str>, line <n>, in pick_warehouse region…" (E2)
- 2026-11-05T11:05:00Z: Incident start (as reported)

## Hypotheses

1. **Code change** (Supported, score 4.20): Commit 7140e258ae changed shop.routing.pick_warehouse, which the failing requests' stack frames pass through. The change may have introduced the error.
   - Supporting: E7, E6, E2, E8, E9. Contradicting: none.
   - Supporting: 0.90 (Commit) + 0.85 (Analyzer) + 0.90 (Log) + 0.95 (Reproduction) + 0.60 (Log). Contradicting: 0. Score = 4.20.
2. **Release** (Challenged, score 0.45): A deployment or release shortly before the errors changed something besides application code (configuration, dependency versions or infrastructure).
   - Supporting: E3, E1. Contradicting: E8.
   - Supporting: 0.50 (Log) + 0.90 (Log). Contradicting: 0.95 (Reproduction). Score = 0.45.
3. **Other change** (Challenged, score 0.05): Commit 9665e081fb ("Name the fallback carrier") landed in the window before the incident and may have caused it.
   - Supporting: E4. Contradicting: E6.
   - Supporting: 0.90 (Commit). Contradicting: 0.85 (Analyzer). Score = 0.05.
4. **Outside the repository** (Challenged, score 0.05): The errors originate outside this repository: in a dependency, the runtime, the database or another service.
   - Supporting: E1. Contradicting: E6.
   - Supporting: 0.90 (Log). Contradicting: 0.85 (Analyzer). Score = 0.05.

## Test runs

- suspect 7140e258ae: pytest Failed (0 passed, 2 failed)
- parent f8d80b8a26: pytest Passed (2 passed, 0 failed)

## Next steps

- Review the diff of 7140e258ae for shop.routing.pick_warehouse.
- Revert or patch the change in a staging environment and confirm the error stops.
- Add a test that reproduces the failing input if none exists.

## Evidence

| Ref | Type | Title | Source | Reliability | Origin |
|---|---|---|---|---|---|
| E1 | Log | 228 records from fulfilment: "POST /orders/route <n> <n>ms" | log_records/78a8fff4-cb85-42be-bb96-1dd65e86fbcb | 0.90 | Demo |
| E2 | Log | 228 records from fulfilment: "Unhandled error on POST /orders/route Traceback (most recent call last): File <str>, line <n>, in pick_warehouse region…" | log_records/7b9cd0ec-09d3-4f5c-ac93-187eed9d64ff | 0.90 | Demo |
| E3 | Log | Records mentioning a deployment or release (1) | log_records/0e9e6d4f-48e9-49fe-9f22-dd5412a63f38 | 0.50 | Demo |
| E4 | Commit | Commit 9665e081fb: Name the fallback carrier | local:p01@9665e081fbf6866c9ad895ca003b96a64839c190 | 0.90 | Demo |
| E5 | SourceFile | Source of shop.routing.pick_warehouse at 9665e081fb | local:p01@9665e081fbf6866c9ad895ca003b96a64839c190:shop/routing.py#L4-L8 | 0.95 | Demo |
| E6 | Analyzer | Stack frame maps to shop.routing.pick_warehouse (shop/routing.py:4) | local:p01@9665e081fbf6866c9ad895ca003b96a64839c190:shop/routing.py#L4-L8 | 0.85 | Demo |
| E7 | Commit | Commit 7140e258ae: Rename region setting | local:p01@7140e258aecf2422e10934e43795c3fea52d19e1 | 0.90 | Demo |
| E8 | Reproduction | Tests fail at 7140e258ae and pass at its parent | test_runs/8c45cf69-cabb-4885-b1de-8efe8c845de0 | 0.95 | Demo |
| E9 | Log | 0 matching error record(s) from fulfilment in the 24 hours before commit 7140e258ae |  | 0.60 | Demo |

## Limitations

- triage: No recorded model run matches this triage input (request key 601aeba10deb). Replay mode never calls a model, so no model output is available. Record a run in live mode or configure a live model.
- log investigator: Only error and fatal records are grouped. Warnings and slow requests are not analysed as errors.
- metrics investigator: No Prometheus is connected to this project. Connect it on the Integrations page to compare metrics with the incident time.
- deployment investigator: No CI/CD source is connected to this project. Connect GitHub Actions, GitLab CI, Azure Pipelines or Jenkins on the Integrations page.
- code investigator: Line ranges of suspect symbols are taken at the head commit. Later commits can shift lines, so a change detected in an older commit is approximate.
- test runner: Python packages come only from the sandbox's offline package set (docs/sandbox.md); the sandbox has no network.
- analyst critic: Some or all evidence is DEMO DATA from the demo fixtures, not live evidence.
