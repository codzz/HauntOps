# Incident report: Order events are not published (BENCHMARK DATA)

> **DEMO DATA.** This report is built from demo fixtures, not live evidence.

- Severity: Critical
- Start: 2026-12-03T13:05:00+00:00
- Generated: 2026-12-29T14:52:57.795272Z by HauntOps from stored records. No model wrote this report.

## Summary

Leading hypothesis: release, proposed, investigative score 1.40. A deployment or release shortly before the errors changed something besides application code (configuration, dependency versions or infrastructure).

The investigative score orders hypotheses by the reliability of supporting minus contradicting evidence. It is not a probability.

## What is known

- 156 records from orders-web: "POST /orders <n> <n>ms" (E1)
- Records mentioning a deployment or release (1) (E2)

## What remains unknown

- Deployment records listing what the release contained.
- No affected service was specified on the incident.
- Metrics (error rate, latency, saturation) for the affected services.
- Deployment records (CI/CD) for the day before the incident.
- Commit history for the incident window (no repository evidence).
- A test result that reproduces the failure.

## Timeline

- 2026-12-03T12:45:00Z: Log records mention a deployment or release (E2)
- 2026-12-03T13:04:53Z: First error of group: 156 records from orders-web: "POST /orders <n> <n>ms" (E1)
- 2026-12-03T13:04:53Z: First error of group: 156 records from orders-web: "KafkaJSProtocolError: This server is not the leader for that topic-partition at createErrorFromCode (/srv/app/node_modu…" (E3)
- 2026-12-03T13:05:00Z: Incident start (as reported)

## Hypotheses

1. **Release** (Proposed, score 1.40): A deployment or release shortly before the errors changed something besides application code (configuration, dependency versions or infrastructure).
   - Supporting: E2, E1. Contradicting: none.
   - Supporting: 0.50 (Log) + 0.90 (Log). Contradicting: 0. Score = 1.40.
2. **Outside the repository** (Challenged, score 0.95): The errors originate outside this repository: a server in a cluster could not accept the request. The log says: "KafkaJSProtocolError: This server is not the leader for that topic-partition".
   - Supporting: E3, E1. Contradicting: E4.
   - Supporting: 0.90 (Log) + 0.90 (Log). Contradicting: 0.85 (Analyzer). Score = 0.95.

## Next steps

- Compare configuration and dependency versions between the previous and the current release.
- Connect deployment records (CI/CD) so release contents can be checked.

## Evidence

| Ref | Type | Title | Source | Reliability | Origin |
|---|---|---|---|---|---|
| E1 | Log | 156 records from orders-web: "POST /orders <n> <n>ms" | log_records/f0b49600-7c38-4742-8207-a0e1d5075176 | 0.90 | Demo |
| E2 | Log | Records mentioning a deployment or release (1) | log_records/a05bb5bd-95d0-4fc5-8101-2e78a6ec3642 | 0.50 | Demo |
| E3 | Log | 156 records from orders-web: "KafkaJSProtocolError: This server is not the leader for that topic-partition at createErrorFromCode (/srv/app/node_modu…" | log_records/0aeeb816-5f0b-4d8b-a4b4-c48caeb5694f | 0.90 | Demo |
| E4 | Analyzer | Stack frame maps to publishOrder (src/publisher.ts:3) | local:o03@d91202536b0aea7a3c28b6eeefdd784c90da42c0:src/publisher.ts#L3-L6 | 0.85 | Demo |
| E5 | SourceFile | Source of publishOrder at d91202536b | local:o03@d91202536b0aea7a3c28b6eeefdd784c90da42c0:src/publisher.ts#L3-L6 | 0.95 | Demo |

## Limitations

- triage: No recorded model run matches this triage input (request key df5570460340). Replay mode never calls a model, so no model output is available. Record a run in live mode or configure a live model.
- log investigator: Only error and fatal records are grouped. Warnings and slow requests are not analysed as errors.
- metrics investigator: No Prometheus is connected to this project. Connect it on the Integrations page to compare metrics with the incident time.
- deployment investigator: No CI/CD source is connected to this project. Connect GitHub Actions, GitLab CI, Azure Pipelines or Jenkins on the Integrations page.
- code investigator: Line ranges of suspect symbols are taken at the head commit. Later commits can shift lines, so a change detected in an older commit is approximate.
- test runner: The code investigator found no commit in the window that changed a symbol named by the stack frames.
- analyst critic: Some or all evidence is DEMO DATA from the demo fixtures, not live evidence.
- analyst critic: Tests were not run: No tests were run: there is no suspect commit to test.
