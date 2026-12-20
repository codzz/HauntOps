# Incident report: Signing service will not start (BENCHMARK DATA)

> **DEMO DATA.** This report is built from demo fixtures, not live evidence.

- Severity: Critical
- Start: 2026-11-30T18:05:00+00:00
- Generated: 2026-12-20T17:42:53.292543Z by HauntOps from stored records. No model wrote this report.

## Summary

Leading hypothesis: outside the repository, proposed, investigative score 1.80. The errors originate outside this repository: in a dependency, the runtime, the database or another service.

The investigative score orders hypotheses by the reliability of supporting minus contradicting evidence. It is not a probability.

## What is known

- 228 records from signer: "POST /sign <n> <n>ms" (E2)
- 49 records from signer: "Error loading shared library libssl.so.<n>: No such file or directory (needed by /usr/local/lib/python3.<n>/lib-dynload…" (E3)

## What remains unknown

- No affected service was specified on the incident.
- Metrics (error rate, latency, saturation) for the affected services.
- Deployment records (CI/CD) for the day before the incident.
- The log evidence contains no stack frames in a supported format, so errors cannot be mapped to code.
- Deployment records are not connected, so it is unknown which of these commits were running at the incident.
- A test result that reproduces the failure.

## Timeline

- 2026-11-30T15:40:00Z: Commit ab5182b0be: Move to a slim base image (E4)
- 2026-11-30T17:58:00Z: Log records mention a deployment or release (E1)
- 2026-11-30T18:02:00Z: First error of group: 49 records from signer: "Error loading shared library libssl.so.<n>: No such file or directory (needed by /usr/local/lib/python3.<n>/lib-dynload…" (E3)
- 2026-11-30T18:03:07Z: First error of group: 228 records from signer: "POST /sign <n> <n>ms" (E2)
- 2026-11-30T18:05:00Z: Incident start (as reported)

## Hypotheses

1. **Outside the repository** (Proposed, score 1.80): The errors originate outside this repository: in a dependency, the runtime, the database or another service.
   - Supporting: E2, E3. Contradicting: none.
   - Supporting: 0.90 (Log) + 0.90 (Log). Contradicting: 0. Score = 1.80.
2. **Release** (Proposed, score 1.40): A deployment or release shortly before the errors changed something besides application code (configuration, dependency versions or infrastructure).
   - Supporting: E1, E2. Contradicting: none.
   - Supporting: 0.50 (Log) + 0.90 (Log). Contradicting: 0. Score = 1.40.
3. **Other change** (Challenged, score 0.90): Commit ab5182b0be ("Move to a slim base image") landed in the window before the incident and may have caused it.
   - Supporting: E4. Contradicting: none.
   - Supporting: 0.90 (Commit). Contradicting: 0. Score = 0.90.

## Next steps

- Check the health and recent changes of the services and dependencies the failing requests call.

## Evidence

| Ref | Type | Title | Source | Reliability | Origin |
|---|---|---|---|---|---|
| E1 | Log | Records mentioning a deployment or release (1) | log_records/7f429e89-1f41-4b35-a5cd-0ee68747daec | 0.50 | Demo |
| E2 | Log | 228 records from signer: "POST /sign <n> <n>ms" | log_records/19f08afe-e180-4d49-b460-29ff3e48ee79 | 0.90 | Demo |
| E3 | Log | 49 records from signer: "Error loading shared library libssl.so.<n>: No such file or directory (needed by /usr/local/lib/python3.<n>/lib-dynload…" | log_records/722b13f0-b5cd-41d7-8edf-0fe8ed3fcdce | 0.90 | Demo |
| E4 | Commit | Commit ab5182b0be: Move to a slim base image | local:d01@ab5182b0be4f8ec2af30f0143077777a541ade89 | 0.90 | Demo |

## Limitations

- triage: No recorded model run matches this triage input (request key 84cd487ac3d7). Replay mode never calls a model, so no model output is available. Record a run in live mode or configure a live model.
- log investigator: Only error and fatal records are grouped. Warnings and slow requests are not analysed as errors.
- metrics investigator: No Prometheus is connected to this project. Connect it on the Integrations page to compare metrics with the incident time.
- deployment investigator: No CI/CD source is connected to this project. Connect GitHub Actions, GitLab CI, Azure Pipelines or Jenkins on the Integrations page.
- code investigator: Line ranges of suspect symbols are taken at the head commit. Later commits can shift lines, so a change detected in an older commit is approximate.
- test runner: The code investigator found no commit in the window that changed a symbol named by the stack frames.
- analyst critic: Some or all evidence is DEMO DATA from the demo fixtures, not live evidence.
- analyst critic: Tests were not run: No tests were run: there is no suspect commit to test.
