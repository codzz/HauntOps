# Incident report: Order notes cannot be saved (BENCHMARK DATA)

> **DEMO DATA.** This report is built from demo fixtures, not live evidence.

- Severity: High
- Start: 2026-12-17T11:30:00+00:00
- Generated: 2026-12-29T14:52:38.523216Z by HauntOps from stored records. No model wrote this report.

## Summary

Leading hypothesis: code change, proposed, investigative score 3.25. Commit 2cf730e37c changed ordernotes.notes.add_note, which the failing requests' stack frames pass through. The change may have introduced the error.

The investigative score orders hypotheses by the reliability of supporting minus contradicting evidence. It is not a probability.

## What is known

- Commit 2cf730e37c: Record who wrote a note (E4)
- 153 records from order-notes: "Saving a note failed Traceback (most recent call last): File <str>, line <n>, in add_note cursor.execute("INSERT psycop…" (E2)
- Stack frame maps to ordernotes.notes.add_note (ordernotes/notes.py:1) (E5)
- 0 matching error record(s) from order-notes in the 24 hours before commit 2cf730e37c (E7)

## What remains unknown

- A test run that shows the failure at the commit and its absence before it.
- No affected service was specified on the incident.
- No log record mentions a deployment or release in the window; the deployment investigator reads CI/CD records.
- Metrics (error rate, latency, saturation) for the affected services.
- Deployment records (CI/CD) for the day before the incident.
- Deployment records are not connected, so it is unknown which of these commits were running at the incident.

## Timeline

- 2026-12-17T10:05:00Z: Commit 2cf730e37c: Record who wrote a note (E4)
- 2026-12-17T11:29:00Z: First error of group: 153 records from order-notes: "POST /notes <n> <n>ms" (E1)
- 2026-12-17T11:29:00Z: First error of group: 153 records from order-notes: "Saving a note failed Traceback (most recent call last): File <str>, line <n>, in add_note cursor.execute("INSERT psycop…" (E2)
- 2026-12-17T11:30:00Z: Incident start (as reported)

## Hypotheses

1. **Code change** (Proposed, score 3.25): Commit 2cf730e37c changed ordernotes.notes.add_note, which the failing requests' stack frames pass through. The change may have introduced the error.
   - Supporting: E4, E5, E2, E7. Contradicting: none.
   - Supporting: 0.90 (Commit) + 0.85 (Analyzer) + 0.90 (Log) + 0.60 (Log). Contradicting: 0. Score = 3.25.
2. **Outside the repository** (Challenged, score 0.05): The errors originate outside this repository: in a dependency, the runtime, the database or another service.
   - Supporting: E1. Contradicting: E5.
   - Supporting: 0.90 (Log). Contradicting: 0.85 (Analyzer). Score = 0.05.

## Test runs

- suspect 2cf730e37c: pytest Passed (1 passed, 0 failed)
- parent ac70581397: pytest Passed (1 passed, 0 failed)

## Next steps

- Review the diff of 2cf730e37c for ordernotes.notes.add_note.
- Revert or patch the change in a staging environment and confirm the error stops.
- Add a test that reproduces the failing input if none exists.

## Evidence

| Ref | Type | Title | Source | Reliability | Origin |
|---|---|---|---|---|---|
| E1 | Log | 153 records from order-notes: "POST /notes <n> <n>ms" | log_records/8d67aa9d-5113-426c-9289-688c08367a96 | 0.90 | Demo |
| E2 | Log | 153 records from order-notes: "Saving a note failed Traceback (most recent call last): File <str>, line <n>, in add_note cursor.execute("INSERT psycop…" | log_records/4a2b5718-4f56-41e8-a4fe-ebbac1213687 | 0.90 | Demo |
| E3 | SourceFile | Source of ordernotes.notes.add_note at 2cf730e37c | local:n04@2cf730e37c3f20b60e508201bd4577b1c4298779:ordernotes/notes.py#L1-L4 | 0.95 | Demo |
| E4 | Commit | Commit 2cf730e37c: Record who wrote a note | local:n04@2cf730e37c3f20b60e508201bd4577b1c4298779 | 0.90 | Demo |
| E5 | Analyzer | Stack frame maps to ordernotes.notes.add_note (ordernotes/notes.py:1) | local:n04@2cf730e37c3f20b60e508201bd4577b1c4298779:ordernotes/notes.py#L1-L4 | 0.85 | Demo |
| E6 | Reproduction | Tests pass at 2cf730e37c and at its parent | test_runs/dcf880b7-65b3-4816-bcd9-09d8454fc9e5 | 0.70 | Demo |
| E7 | Log | 0 matching error record(s) from order-notes in the 24 hours before commit 2cf730e37c |  | 0.60 | Demo |

## Limitations

- triage: No recorded model run matches this triage input (request key a0cf8978f80d). Replay mode never calls a model, so no model output is available. Record a run in live mode or configure a live model.
- log investigator: Only error and fatal records are grouped. Warnings and slow requests are not analysed as errors.
- metrics investigator: No Prometheus is connected to this project. Connect it on the Integrations page to compare metrics with the incident time.
- deployment investigator: No CI/CD source is connected to this project. Connect GitHub Actions, GitLab CI, Azure Pipelines or Jenkins on the Integrations page.
- code investigator: 2 SQL file(s) were not indexed: no code analyzer for SQL yet.
- code investigator: Line ranges of suspect symbols are taken at the head commit. Later commits can shift lines, so a change detected in an older commit is approximate.
- test runner: Python packages come only from the sandbox's offline package set (docs/sandbox.md); the sandbox has no network.
- analyst critic: Some or all evidence is DEMO DATA from the demo fixtures, not live evidence.
