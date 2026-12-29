# Incident report: Checkout cannot calculate tax (BENCHMARK DATA)

> **DEMO DATA.** This report is built from demo fixtures, not live evidence.

- Severity: Critical
- Start: 2026-12-07T00:00:00+00:00
- Generated: 2026-12-29T14:52:58.244378Z by HauntOps from stored records. No model wrote this report.

## Summary

Leading hypothesis: outside the repository, challenged, investigative score 0.95. The errors originate outside this repository: a secure connection to another system could not be set up. The log says: "Error: certificate has expired".

The investigative score orders hypotheses by the reliability of supporting minus contradicting evidence. It is not a probability.

## What is known

- 250 records from checkout-web: "Error: certificate has expired at TLSSocket.onConnectSecure (node:_tls_wrap:<n>:<n>) at TLSSocket.emit (node:events:<n>…" (E2)
- 250 records from checkout-web: "POST /checkout/tax <n> <n>ms" (E1)

## What remains unknown

- No affected service was specified on the incident.
- No log record mentions a deployment or release in the window; the deployment investigator reads CI/CD records.
- Metrics (error rate, latency, saturation) for the affected services.
- Deployment records (CI/CD) for the day before the incident.
- Deployment records are not connected, so it is unknown which of these commits were running at the incident.
- A test result that reproduces the failure.

## Timeline

- 2026-12-06T21:50:00Z: Commit fa7f9c40d1: Add gift notes (E6)
- 2026-12-06T22:40:00Z: Commit e4a6bb5101: Offer express delivery (E4)
- 2026-12-07T00:00:00Z: Incident start (as reported)
- 2026-12-07T00:00:10Z: First error of group: 250 records from checkout-web: "POST /checkout/tax <n> <n>ms" (E1)
- 2026-12-07T00:00:10Z: First error of group: 250 records from checkout-web: "Error: certificate has expired at TLSSocket.onConnectSecure (node:_tls_wrap:<n>:<n>) at TLSSocket.emit (node:events:<n>…" (E2)

## Hypotheses

1. **Outside the repository** (Challenged, score 0.95): The errors originate outside this repository: a secure connection to another system could not be set up. The log says: "Error: certificate has expired".
   - Supporting: E2, E1. Contradicting: E5.
   - Supporting: 0.90 (Log) + 0.90 (Log). Contradicting: 0.85 (Analyzer). Score = 0.95.
2. **Other change** (Challenged, score 0.05): Commit e4a6bb5101 ("Offer express delivery") landed in the window before the incident and may have caused it.
   - Supporting: E4. Contradicting: E5.
   - Supporting: 0.90 (Commit). Contradicting: 0.85 (Analyzer). Score = 0.05.
3. **Other change** (Challenged, score 0.05): Commit fa7f9c40d1 ("Add gift notes") landed in the window before the incident and may have caused it.
   - Supporting: E6. Contradicting: E5.
   - Supporting: 0.90 (Commit). Contradicting: 0.85 (Analyzer). Score = 0.05.

## Next steps

- Check the health and recent changes of the services and dependencies the failing requests call.

## Evidence

| Ref | Type | Title | Source | Reliability | Origin |
|---|---|---|---|---|---|
| E1 | Log | 250 records from checkout-web: "POST /checkout/tax <n> <n>ms" | log_records/915a0570-79d4-4f60-894f-7fea8fc2b19f | 0.90 | Demo |
| E2 | Log | 250 records from checkout-web: "Error: certificate has expired at TLSSocket.onConnectSecure (node:_tls_wrap:<n>:<n>) at TLSSocket.emit (node:events:<n>…" | log_records/dbf30a5e-59f5-4601-ad99-762f2a3898e2 | 0.90 | Demo |
| E3 | SourceFile | Source of taxFor at e4a6bb5101 | local:o06@e4a6bb5101132721e8957959bf8e09960edd1282:src/tax.ts#L3-L6 | 0.95 | Demo |
| E4 | Commit | Commit e4a6bb5101: Offer express delivery | local:o06@e4a6bb5101132721e8957959bf8e09960edd1282 | 0.90 | Demo |
| E5 | Analyzer | Stack frame maps to taxFor (src/tax.ts:3) | local:o06@e4a6bb5101132721e8957959bf8e09960edd1282:src/tax.ts#L3-L6 | 0.85 | Demo |
| E6 | Commit | Commit fa7f9c40d1: Add gift notes | local:o06@fa7f9c40d1b9786bb28b0141abad308ede48c648 | 0.90 | Demo |

## Limitations

- triage: No recorded model run matches this triage input (request key 76b2c9a13583). Replay mode never calls a model, so no model output is available. Record a run in live mode or configure a live model.
- log investigator: Only error and fatal records are grouped. Warnings and slow requests are not analysed as errors.
- metrics investigator: No Prometheus is connected to this project. Connect it on the Integrations page to compare metrics with the incident time.
- deployment investigator: No CI/CD source is connected to this project. Connect GitHub Actions, GitLab CI, Azure Pipelines or Jenkins on the Integrations page.
- code investigator: Line ranges of suspect symbols are taken at the head commit. Later commits can shift lines, so a change detected in an older commit is approximate.
- test runner: The code investigator found no commit in the window that changed a symbol named by the stack frames.
- analyst critic: Some or all evidence is DEMO DATA from the demo fixtures, not live evidence.
- analyst critic: Tests were not run: No tests were run: there is no suspect commit to test.
