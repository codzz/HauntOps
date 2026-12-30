# Incident report

The report stage is the last stage of an investigation. It calls no model: it assembles the report from records already stored for this investigation, so every statement can be traced to its source.

- **Structured content:** `contracts/incident-report.schema.json`, stored in `incident_reports.content`, returned by `GET /api/v1/incidents/{id}/report[?investigationId=]` (204 when none exists yet).
- **Markdown:** `GET /api/v1/incidents/{id}/report.md` returns the report text as a file download: the latest edited version, or the generated one with `?version=generated` (`text/markdown`, `Content-Disposition: attachment`), so browsers never render its untrusted text as HTML.
- **Event:** `report.generated` is written in the same transaction as the report.

## Contents

| Section | Source |
|---|---|
| Summary | the leading hypothesis (kind, status, investigative score, explanation) |
| What is known | evidence that supports the leading hypothesis, most reliable first; each line cites one reference (E1, E2, ...) |
| What remains unknown | the leading hypothesis's missing evidence, then every stage's missing information |
| Timeline | reported start, commits, first error of each error group, deployment mentions, CI/CD runs, metrics that rose; each item cites its evidence |
| Hypotheses | all ranked hypotheses with supporting and contradicting references and the score arithmetic |
| Test runs | every stored sandbox run |
| Next steps | the leading hypothesis's verification plan |
| Similar resolved incidents | full-text matches among resolved incidents of the same project, shown as hints, not evidence |
| Evidence | every evidence item of the investigation with its reference, source, reliability and origin |
| Limitations | every stage's limitations |

If any cited record is demo data the report's origin is `Demo`, and both the UI and the Markdown say DEMO DATA at the top.
