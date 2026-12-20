# Incident report: Refunds API down after release (BENCHMARK DATA)

> **DEMO DATA.** This report is built from demo fixtures, not live evidence.

- Severity: High
- Start: 2026-12-01T10:02:00+00:00
- Generated: 2026-12-20T17:42:53.363413Z by HauntOps from stored records. No model wrote this report.

## Summary

Leading hypothesis: release, proposed, investigative score 1.40. A deployment or release shortly before the errors changed something besides application code (configuration, dependency versions or infrastructure).

The investigative score orders hypotheses by the reliability of supporting minus contradicting evidence. It is not a probability.

## What is known

- 177 records from refunds-api: "POST /refunds <n> <n>ms" (E1)
- Records mentioning a deployment or release (1) (E3)

## What remains unknown

- Deployment records listing what the release contained.
- No affected service was specified on the incident.
- Metrics (error rate, latency, saturation) for the affected services.
- Deployment records (CI/CD) for the day before the incident.
- Deployment records are not connected, so it is unknown which of these commits were running at the incident.
- A test result that reproduces the failure.

## Timeline

- 2026-12-01T09:30:00Z: Commit 55b53c49ca: Drop unused settings (E5)
- 2026-12-01T09:58:00Z: Log records mention a deployment or release (E3)
- 2026-12-01T10:00:30Z: First error of group: 25 records from refunds-api: "Startup failed Traceback (most recent call last): File <str>, line <n>, in load raise MissingSetting(f<str>) refundsapi…" (E2)
- 2026-12-01T10:01:12Z: First error of group: 177 records from refunds-api: "POST /refunds <n> <n>ms" (E1)
- 2026-12-01T10:02:00Z: Incident start (as reported)

## Hypotheses

1. **Release** (Proposed, score 1.40): A deployment or release shortly before the errors changed something besides application code (configuration, dependency versions or infrastructure).
   - Supporting: E3, E1. Contradicting: none.
   - Supporting: 0.50 (Log) + 0.90 (Log). Contradicting: 0. Score = 1.40.
2. **Other change** (Challenged, score 0.05): Commit 55b53c49ca ("Drop unused settings") landed in the window before the incident and may have caused it.
   - Supporting: E5. Contradicting: E4.
   - Supporting: 0.90 (Commit). Contradicting: 0.85 (Analyzer). Score = 0.05.
3. **Outside the repository** (Challenged, score 0.05): The errors originate outside this repository: in a dependency, the runtime, the database or another service.
   - Supporting: E1. Contradicting: E4.
   - Supporting: 0.90 (Log). Contradicting: 0.85 (Analyzer). Score = 0.05.

## Next steps

- Compare configuration and dependency versions between the previous and the current release.
- Connect deployment records (CI/CD) so release contents can be checked.

## Evidence

| Ref | Type | Title | Source | Reliability | Origin |
|---|---|---|---|---|---|
| E1 | Log | 177 records from refunds-api: "POST /refunds <n> <n>ms" | log_records/ed96fe08-f9c4-4ddd-8076-a6246c960fdb | 0.90 | Demo |
| E2 | Log | 25 records from refunds-api: "Startup failed Traceback (most recent call last): File <str>, line <n>, in load raise MissingSetting(f<str>) refundsapi…" | log_records/6f6fd06f-1d40-4479-942c-434538f14bad | 0.90 | Demo |
| E3 | Log | Records mentioning a deployment or release (1) | log_records/2481065b-0535-426e-9a08-3d8bb9bc0c0b | 0.50 | Demo |
| E4 | Analyzer | Stack frame maps to refundsapi.config.load (refundsapi/config.py:10) | local:d02@55b53c49caf8919f166865b328e0be3669299bca:refundsapi/config.py#L10-L14 | 0.85 | Demo |
| E5 | Commit | Commit 55b53c49ca: Drop unused settings | local:d02@55b53c49caf8919f166865b328e0be3669299bca | 0.90 | Demo |
| E6 | SourceFile | Source of refundsapi.config.load at 55b53c49ca | local:d02@55b53c49caf8919f166865b328e0be3669299bca:refundsapi/config.py#L10-L14 | 0.95 | Demo |

## Limitations

- triage: No recorded model run matches this triage input (request key c5a2952ad42e). Replay mode never calls a model, so no model output is available. Record a run in live mode or configure a live model.
- log investigator: Only error and fatal records are grouped. Warnings and slow requests are not analysed as errors.
- metrics investigator: No Prometheus is connected to this project. Connect it on the Integrations page to compare metrics with the incident time.
- deployment investigator: No CI/CD source is connected to this project. Connect GitHub Actions, GitLab CI, Azure Pipelines or Jenkins on the Integrations page.
- code investigator: Line ranges of suspect symbols are taken at the head commit. Later commits can shift lines, so a change detected in an older commit is approximate.
- test runner: The code investigator found no commit in the window that changed a symbol named by the stack frames.
- analyst critic: Some or all evidence is DEMO DATA from the demo fixtures, not live evidence.
- analyst critic: Tests were not run: No tests were run: there is no suspect commit to test.
