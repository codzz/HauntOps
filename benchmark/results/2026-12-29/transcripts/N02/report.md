# Incident report: Baskets are not saved (BENCHMARK DATA)

> **DEMO DATA.** This report is built from demo fixtures, not live evidence.

- Severity: High
- Start: 2026-12-15T16:40:00+00:00
- Generated: 2026-12-29T14:52:32.012643Z by HauntOps from stored records. No model wrote this report.

## Summary

Leading hypothesis: outside the repository, challenged, investigative score 1.05. The errors originate outside this repository: in a dependency, the runtime, the database or another service.

The investigative score orders hypotheses by the reliability of supporting minus contradicting evidence. It is not a probability.

## What is known

- 306 records from baskets: "GET /baskets/{customer} <n> <n>ms" (E2)
- 204 records from baskets: "PUT /baskets/{customer} <n> <n>ms" (E3)

## What remains unknown

- No affected service was specified on the incident.
- No log record mentions a deployment or release in the window; the deployment investigator reads CI/CD records.
- Metrics (error rate, latency, saturation) for the affected services.
- Deployment records (CI/CD) for the day before the incident.
- Deployment records are not connected, so it is unknown which of these commits were running at the incident.
- A test result that reproduces the failure.

## Timeline

- 2026-12-15T15:10:00Z: Commit 9e8b2c515d: Ignore empty basket entries (E6)
- 2026-12-15T16:39:04Z: First error of group: 510 records from baskets: "Unhandled exception while handling PUT /baskets/{customer}: StackExchange.Redis.RedisServerException: MISCONF Redis is …" (E1)
- 2026-12-15T16:39:04Z: First error of group: 306 records from baskets: "GET /baskets/{customer} <n> <n>ms" (E2)
- 2026-12-15T16:39:10Z: First error of group: 204 records from baskets: "PUT /baskets/{customer} <n> <n>ms" (E3)
- 2026-12-15T16:40:00Z: Incident start (as reported)

## Hypotheses

1. **Outside the repository** (Challenged, score 1.05): The errors originate outside this repository: in a dependency, the runtime, the database or another service.
   - Supporting: E2, E3. Contradicting: E4.
   - Supporting: 0.90 (Log) + 0.90 (Log). Contradicting: 0.75 (Analyzer). Score = 1.05.
2. **Other change** (Challenged, score 0.15): Commit 9e8b2c515d ("Ignore empty basket entries") landed in the window before the incident and may have caused it.
   - Supporting: E6. Contradicting: E4.
   - Supporting: 0.90 (Commit). Contradicting: 0.75 (Analyzer). Score = 0.15.

## Next steps

- Check the health and recent changes of the services and dependencies the failing requests call.

## Evidence

| Ref | Type | Title | Source | Reliability | Origin |
|---|---|---|---|---|---|
| E1 | Log | 510 records from baskets: "Unhandled exception while handling PUT /baskets/{customer}: StackExchange.Redis.RedisServerException: MISCONF Redis is …" | log_records/3135c954-8eb2-4b7b-9632-9905b9ae44c3 | 0.90 | Demo |
| E2 | Log | 306 records from baskets: "GET /baskets/{customer} <n> <n>ms" | log_records/0c0be508-cdab-4e3c-b4aa-9725c2398bc6 | 0.90 | Demo |
| E3 | Log | 204 records from baskets: "PUT /baskets/{customer} <n> <n>ms" | log_records/7095bfc0-ea5f-4145-8637-78ac9415c27b | 0.90 | Demo |
| E4 | Analyzer | Stack frame maps to Baskets.BasketStore.Save (src/Baskets/BasketStore.cs:11) | local:n02@9e8b2c515d022708037748d5ac1675ae2eebdf0e:src/Baskets/BasketStore.cs#L11-L11 | 0.75 | Demo |
| E5 | SourceFile | Source of Baskets.BasketStore.Save at 9e8b2c515d | local:n02@9e8b2c515d022708037748d5ac1675ae2eebdf0e:src/Baskets/BasketStore.cs#L11-L11 | 0.95 | Demo |
| E6 | Commit | Commit 9e8b2c515d: Ignore empty basket entries | local:n02@9e8b2c515d022708037748d5ac1675ae2eebdf0e | 0.90 | Demo |

## Limitations

- triage: No recorded model run matches this triage input (request key 3a046289bd42). Replay mode never calls a model, so no model output is available. Record a run in live mode or configure a live model.
- log investigator: Only error and fatal records are grouped. Warnings and slow requests are not analysed as errors.
- metrics investigator: No Prometheus is connected to this project. Connect it on the Integrations page to compare metrics with the incident time.
- deployment investigator: No CI/CD source is connected to this project. Connect GitHub Actions, GitLab CI, Azure Pipelines or Jenkins on the Integrations page.
- code investigator: Line ranges of suspect symbols are taken at the head commit. Later commits can shift lines, so a change detected in an older commit is approximate.
- test runner: The code investigator found no commit in the window that changed a symbol named by the stack frames.
- analyst critic: Some or all evidence is DEMO DATA from the demo fixtures, not live evidence.
- analyst critic: Tests were not run: No tests were run: there is no suspect commit to test.
