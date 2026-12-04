# Evidence and reporting: design

- Evidence table (`evidence`) written by the worker in the same transaction as the event that announces it, so the UI refetches on each new event. `origin` is Live, Demo or Recorded.
- Redaction: `hauntops_worker/safety.py` patterns (private keys, cloud and GitHub tokens, JWTs, bearer tokens, URL credentials, `password=` style assignments).
- Search: generated `tsvector` columns with GIN indexes on incidents and evidence, queried with `websearch_to_tsquery` and `ts_headline`, joined to the caller's project memberships. See `docs/search.md`.
- Report: the report stage reads evidence and hypotheses back from PostgreSQL and validates the report against `contracts/` before storing it in `incident_reports`. References are short ids (`E1`, `E2`) that map to evidence ids. The worker also renders the Markdown, which the API serves as a `text/markdown` download so a browser never renders it as HTML. See `docs/report.md`.
- Web: evidence, root cause analysis and report are separate tabs on the incident page.

## Tests
- Worker: `test_report.py` (every reference resolves; no invented facts), `test_log_investigator.py` (redaction, grouping).
- API: `LogsAndEvidenceTests.cs`, `SearchTests.cs`, `ReportTests.cs`, each with a cross-project isolation test.
- E2E: evidence, hypotheses and report of a demo investigation; full-text search.
