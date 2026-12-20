# Incident report: Order exports fail (BENCHMARK DATA)

> **DEMO DATA.** This report is built from demo fixtures, not live evidence.

- Severity: Medium
- Start: 2026-11-24T12:10:00+00:00
- Generated: 2026-12-20T17:43:07.645917Z by HauntOps from stored records. No model wrote this report.

## Summary

Leading hypothesis: code change, challenged, investigative score 1.80. Commit 4183244bdb changed exports.export.write_csv, which the failing requests' stack frames pass through. The change may have introduced the error.

The investigative score orders hypotheses by the reliability of supporting minus contradicting evidence. It is not a probability.

## What is known

- Commit 4183244bdb: Write exports as UTF-8 (E4)
- 52 records from exports: "Export failed Traceback (most recent call last): File <str>, line <n>, in write_csv with target.open(<str>, newline=<st…" (E1)
- Stack frame maps to exports.export.write_csv (exports/export.py:5) (E5)

## What remains unknown

- A test run that shows the failure at the commit and its absence before it.
- No affected service was specified on the incident.
- No log record mentions a deployment or release in the window; the deployment investigator reads CI/CD records.
- Metrics (error rate, latency, saturation) for the affected services.
- Deployment records (CI/CD) for the day before the incident.
- Deployment records are not connected, so it is unknown which of these commits were running at the incident.

## Timeline

- 2026-11-24T08:55:00Z: Commit 4183244bdb: Write exports as UTF-8 (E4)
- 2026-11-24T12:08:49Z: First error of group: 52 records from exports: "Export failed Traceback (most recent call last): File <str>, line <n>, in write_csv with target.open(<str>, newline=<st…" (E1)
- 2026-11-24T12:08:50Z: First error of group: 52 records from exports: "POST /exports <n> <n>ms" (E2)
- 2026-11-24T12:10:00Z: Incident start (as reported)

## Hypotheses

1. **Code change** (Challenged, score 1.80): Commit 4183244bdb changed exports.export.write_csv, which the failing requests' stack frames pass through. The change may have introduced the error.
   - Supporting: E4, E5, E1. Contradicting: E7.
   - Supporting: 0.90 (Commit) + 0.85 (Analyzer) + 0.90 (Log). Contradicting: 0.85 (Log). Score = 1.80.
2. **Outside the repository** (Challenged, score 0.05): The errors originate outside this repository: in a dependency, the runtime, the database or another service.
   - Supporting: E2. Contradicting: E5.
   - Supporting: 0.90 (Log). Contradicting: 0.85 (Analyzer). Score = 0.05.

## Test runs

- suspect 4183244bdb: pytest Passed (2 passed, 0 failed)
- parent b79df3619f: pytest Passed (2 passed, 0 failed)

## Next steps

- Review the diff of 4183244bdb for exports.export.write_csv.
- Revert or patch the change in a staging environment and confirm the error stops.
- Add a test that reproduces the failing input if none exists.

## Evidence

| Ref | Type | Title | Source | Reliability | Origin |
|---|---|---|---|---|---|
| E1 | Log | 52 records from exports: "Export failed Traceback (most recent call last): File <str>, line <n>, in write_csv with target.open(<str>, newline=<st…" | log_records/f6a00610-503f-4d0c-99cc-a84a3831e786 | 0.90 | Demo |
| E2 | Log | 52 records from exports: "POST /exports <n> <n>ms" | log_records/36bd5477-e367-497e-9569-14a5e2311997 | 0.90 | Demo |
| E3 | SourceFile | Source of exports.export.write_csv at 4183244bdb | local:p08@4183244bdb144739d4e07daadac7272c6d0fec4e:exports/export.py#L5-L11 | 0.95 | Demo |
| E4 | Commit | Commit 4183244bdb: Write exports as UTF-8 | local:p08@4183244bdb144739d4e07daadac7272c6d0fec4e | 0.90 | Demo |
| E5 | Analyzer | Stack frame maps to exports.export.write_csv (exports/export.py:5) | local:p08@4183244bdb144739d4e07daadac7272c6d0fec4e:exports/export.py#L5-L11 | 0.85 | Demo |
| E6 | Reproduction | Tests pass at 4183244bdb and at its parent | test_runs/d0ff3bec-ff19-4c4d-91ef-459231f40702 | 0.70 | Demo |
| E7 | Log | 12 matching error record(s) from exports in the 24 hours before commit 4183244bdb |  | 0.85 | Demo |

## Limitations

- triage: No recorded model run matches this triage input (request key 069ff4783fe8). Replay mode never calls a model, so no model output is available. Record a run in live mode or configure a live model.
- log investigator: Only error and fatal records are grouped. Warnings and slow requests are not analysed as errors.
- metrics investigator: No Prometheus is connected to this project. Connect it on the Integrations page to compare metrics with the incident time.
- deployment investigator: No CI/CD source is connected to this project. Connect GitHub Actions, GitLab CI, Azure Pipelines or Jenkins on the Integrations page.
- code investigator: Line ranges of suspect symbols are taken at the head commit. Later commits can shift lines, so a change detected in an older commit is approximate.
- test runner: Python packages come only from the sandbox's offline package set (docs/sandbox.md); the sandbox has no network.
- analyst critic: Some or all evidence is DEMO DATA from the demo fixtures, not live evidence.
