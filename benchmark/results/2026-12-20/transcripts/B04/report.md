# Incident report: Reservations fail for every product (BENCHMARK DATA)

> **DEMO DATA.** This report is built from demo fixtures, not live evidence.

- Severity: Critical
- Start: 2026-11-16T16:30:00+00:00
- Generated: 2026-12-20T17:42:33.925048Z by HauntOps from stored records. No model wrote this report.

## Summary

Leading hypothesis: code change, challenged, investigative score 2.35. Commit 55f0794663 changed Inventory.StockLedger.Reserve, which the failing requests' stack frames pass through. The change may have introduced the error.

The investigative score orders hypotheses by the reliability of supporting minus contradicting evidence. It is not a probability.

## What is known

- Commit 55f0794663: Clarify stock ledger messages (E7)
- 182 records from inventory: "Unhandled exception while handling POST /api/reservations: System.Collections.Generic.KeyNotFoundException: The given k…" (E3)
- Stack frame maps to Inventory.StockLedger.Reserve (src/Inventory/StockLedger.cs:7) (E9)
- 0 matching error record(s) from inventory in the 24 hours before commit 55f0794663 (E11)

## What remains unknown

- No affected service was specified on the incident.
- Metrics (error rate, latency, saturation) for the affected services.
- Deployment records (CI/CD) for the day before the incident.
- Deployment records are not connected, so it is unknown which of these commits were running at the incident.

## Timeline

- 2026-11-16T15:40:00Z: Commit 355637f56b: Normalise SKU casing at the API edge (E4)
- 2026-11-16T16:05:00Z: Commit 55f0794663: Clarify stock ledger messages (E7)
- 2026-11-16T16:26:00Z: Log records mention a deployment or release (E1)
- 2026-11-16T16:28:07Z: First error of group: 182 records from inventory: "POST /api/reservations <n> <n>ms" (E2)
- 2026-11-16T16:28:07Z: First error of group: 182 records from inventory: "Unhandled exception while handling POST /api/reservations: System.Collections.Generic.KeyNotFoundException: The given k…" (E3)
- 2026-11-16T16:30:00Z: Incident start (as reported)

## Hypotheses

1. **Code change** (Challenged, score 2.35): Commit 55f0794663 changed Inventory.StockLedger.Reserve, which the failing requests' stack frames pass through. The change may have introduced the error.
   - Supporting: E7, E9, E3, E11. Contradicting: E10.
   - Supporting: 0.90 (Commit) + 0.75 (Analyzer) + 0.90 (Log) + 0.60 (Log). Contradicting: 0.80 (Reproduction). Score = 2.35.
2. **Release** (Proposed, score 1.40): A deployment or release shortly before the errors changed something besides application code (configuration, dependency versions or infrastructure).
   - Supporting: E1, E2. Contradicting: none.
   - Supporting: 0.50 (Log) + 0.90 (Log). Contradicting: 0. Score = 1.40.
3. **Other change** (Rejected, score -0.60): Commit 355637f56b ("Normalise SKU casing at the API edge") landed in the window before the incident and may have caused it.
   - Supporting: E4. Contradicting: E8, E9.
   - Supporting: 0.90 (Commit). Contradicting: 0.75 (Analyzer) + 0.75 (Analyzer). Score = -0.60.
4. **Outside the repository** (Rejected, score -0.60): The errors originate outside this repository: in a dependency, the runtime, the database or another service.
   - Supporting: E2. Contradicting: E8, E9.
   - Supporting: 0.90 (Log). Contradicting: 0.75 (Analyzer) + 0.75 (Analyzer). Score = -0.60.

## Test runs

- suspect 55f0794663: dotnet-test Failed (0 passed, 3 failed)
- parent 355637f56b: dotnet-test Failed (0 passed, 3 failed)

## Next steps

- Review the diff of 55f0794663 for Inventory.StockLedger.Reserve.
- Revert or patch the change in a staging environment and confirm the error stops.
- Add a test that reproduces the failing input if none exists.

## Evidence

| Ref | Type | Title | Source | Reliability | Origin |
|---|---|---|---|---|---|
| E1 | Log | Records mentioning a deployment or release (1) | log_records/577618ea-3b0d-48fb-a6a3-90cef05c9601 | 0.50 | Demo |
| E2 | Log | 182 records from inventory: "POST /api/reservations <n> <n>ms" | log_records/d70c2d2d-78c7-4018-946a-6f8a366ff9a9 | 0.90 | Demo |
| E3 | Log | 182 records from inventory: "Unhandled exception while handling POST /api/reservations: System.Collections.Generic.KeyNotFoundException: The given k…" | log_records/1287d234-60ed-4174-b42f-2f31c2b84a56 | 0.90 | Demo |
| E4 | Commit | Commit 355637f56b: Normalise SKU casing at the API edge | local:b04@355637f56b73fcc4711ee7c6e3154afae5a25ca1 | 0.90 | Demo |
| E5 | SourceFile | Source of Inventory.StockLedger.Reserve at 55f0794663 | local:b04@55f0794663de2138848d189cffb34e3bd1dae70f:src/Inventory/StockLedger.cs#L7-L13 | 0.95 | Demo |
| E6 | SourceFile | Source of Inventory.ReservationService.Reserve at 55f0794663 | local:b04@55f0794663de2138848d189cffb34e3bd1dae70f:src/Inventory/ReservationService.cs#L5-L5 | 0.95 | Demo |
| E7 | Commit | Commit 55f0794663: Clarify stock ledger messages | local:b04@55f0794663de2138848d189cffb34e3bd1dae70f | 0.90 | Demo |
| E8 | Analyzer | Stack frame maps to Inventory.ReservationService.Reserve (src/Inventory/ReservationService.cs:5) | local:b04@55f0794663de2138848d189cffb34e3bd1dae70f:src/Inventory/ReservationService.cs#L5-L5 | 0.75 | Demo |
| E9 | Analyzer | Stack frame maps to Inventory.StockLedger.Reserve (src/Inventory/StockLedger.cs:7) | local:b04@55f0794663de2138848d189cffb34e3bd1dae70f:src/Inventory/StockLedger.cs#L7-L13 | 0.75 | Demo |
| E10 | Reproduction | Tests fail at 55f0794663 and at its parent | test_runs/8223cd80-22f0-4810-adef-edc8d3bfdd53 | 0.80 | Demo |
| E11 | Log | 0 matching error record(s) from inventory in the 24 hours before commit 55f0794663 |  | 0.60 | Demo |

## Limitations

- triage: No recorded model run matches this triage input (request key 07ec05642987). Replay mode never calls a model, so no model output is available. Record a run in live mode or configure a live model.
- log investigator: Only error and fatal records are grouped. Warnings and slow requests are not analysed as errors.
- metrics investigator: No Prometheus is connected to this project. Connect it on the Integrations page to compare metrics with the incident time.
- deployment investigator: No CI/CD source is connected to this project. Connect GitHub Actions, GitLab CI, Azure Pipelines or Jenkins on the Integrations page.
- code investigator: Line ranges of suspect symbols are taken at the head commit. Later commits can shift lines, so a change detected in an older commit is approximate.
- test runner: Only packages pre-restored in the sandbox image are available; the sandbox has no network.
- analyst critic: Some or all evidence is DEMO DATA from the demo fixtures, not live evidence.
