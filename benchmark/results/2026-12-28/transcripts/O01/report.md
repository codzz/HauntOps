# Incident report: Address lookups fail at checkout (BENCHMARK DATA)

> **DEMO DATA.** This report is built from demo fixtures, not live evidence.

- Severity: High
- Start: 2026-12-01T10:20:00+00:00
- Generated: 2026-12-28T16:21:19.431326Z by HauntOps from stored records. No model wrote this report.

## Summary

Leading hypothesis: other change, challenged, investigative score 0.15. Commit ae33048a85 ("Show addresses on one line") landed in the window before the incident and may have caused it.

The investigative score orders hypotheses by the reliability of supporting minus contradicting evidence. It is not a probability.

## What is known

- Commit ae33048a85: Show addresses on one line (E4)

## What remains unknown

- Which services are affected (no error group names one).
- No affected service was specified on the incident.
- No log record mentions a deployment or release in the window; the deployment investigator reads CI/CD records.
- Metrics (error rate, latency, saturation) for the affected services.
- Deployment records (CI/CD) for the day before the incident.
- Deployment records are not connected, so it is unknown which of these commits were running at the incident.
- A test result that reproduces the failure.

## Timeline

- 2026-12-01T09:15:00Z: Commit ae33048a85: Show addresses on one line (E4)
- 2026-12-01T10:18:21Z: First error of group: 206 records from addresses: "GET /addresses/locate <n> <n>ms" (E1)
- 2026-12-01T10:18:21Z: First error of group: 206 records from addresses: "Unhandled exception while handling GET /addresses/locate: Addresses.GeocodingException: geocoding provider answered <n>…" (E2)
- 2026-12-01T10:20:00Z: Incident start (as reported)

## Hypotheses

1. **Other change** (Challenged, score 0.15): Commit ae33048a85 ("Show addresses on one line") landed in the window before the incident and may have caused it.
   - Supporting: E4. Contradicting: E3.
   - Supporting: 0.90 (Commit). Contradicting: 0.75 (Analyzer). Score = 0.15.
2. **Outside the repository** (Challenged, score 0.15): The errors originate outside this repository: in a dependency, the runtime, the database or another service.
   - Supporting: E1. Contradicting: E3.
   - Supporting: 0.90 (Log). Contradicting: 0.75 (Analyzer). Score = 0.15.

## Next steps

- Check whether code changed by ae33048a85 runs in the failing requests.

## Evidence

| Ref | Type | Title | Source | Reliability | Origin |
|---|---|---|---|---|---|
| E1 | Log | 206 records from addresses: "GET /addresses/locate <n> <n>ms" | log_records/e966b6dd-83e4-4bbf-be79-7098fbe4cee0 | 0.90 | Demo |
| E2 | Log | 206 records from addresses: "Unhandled exception while handling GET /addresses/locate: Addresses.GeocodingException: geocoding provider answered <n>…" | log_records/db78f853-d60f-45f5-9f11-9c454080a900 | 0.90 | Demo |
| E3 | Analyzer | Stack frame maps to Addresses.Geocoder.Find (src/Addresses/Geocoder.cs:14) | local:o01@ae33048a85f7d28990963316b4c78cb6564b3428:src/Addresses/Geocoder.cs#L14-L19 | 0.75 | Demo |
| E4 | Commit | Commit ae33048a85: Show addresses on one line | local:o01@ae33048a85f7d28990963316b4c78cb6564b3428 | 0.90 | Demo |
| E5 | SourceFile | Source of Addresses.Geocoder.Find at ae33048a85 | local:o01@ae33048a85f7d28990963316b4c78cb6564b3428:src/Addresses/Geocoder.cs#L14-L19 | 0.95 | Demo |

## Limitations

- triage: No recorded model run matches this triage input (request key bc33343a8dae). Replay mode never calls a model, so no model output is available. Record a run in live mode or configure a live model.
- log investigator: Only error and fatal records are grouped. Warnings and slow requests are not analysed as errors.
- metrics investigator: No Prometheus is connected to this project. Connect it on the Integrations page to compare metrics with the incident time.
- deployment investigator: No CI/CD source is connected to this project. Connect GitHub Actions, GitLab CI, Azure Pipelines or Jenkins on the Integrations page.
- code investigator: Line ranges of suspect symbols are taken at the head commit. Later commits can shift lines, so a change detected in an older commit is approximate.
- test runner: The code investigator found no commit in the window that changed a symbol named by the stack frames.
- analyst critic: Some or all evidence is DEMO DATA from the demo fixtures, not live evidence.
- analyst critic: Tests were not run: No tests were run: there is no suspect commit to test.
