# Investigation engine: requirements

## Introduction
A Python LangGraph worker that investigates an incident and produces evidence-linked hypotheses and a report. Covers Tasks 5-10.

## Requirements

### R1 Job processing
- The worker SHALL claim jobs with `FOR UPDATE SKIP LOCKED`, renew leases, retry with bounded backoff, and process idempotently.
- Permanently failed jobs SHALL stay visible with error details.

### R2 Agents
- Stages: triage, log investigator, code investigator, analyst/critic, report, proposed action.
- All agent input and output SHALL be validated Pydantic models with status, summary, findings, evidence IDs, missing information, limitations and errors.
- IF a source is unavailable THEN the agent SHALL record the limitation. It SHALL NOT invent commits, log lines, test results, source lines or integration responses.

### R3 Evidence
- Every important finding SHALL be persisted as evidence with source reference, original timestamp, collection timestamp, excerpt and reliability notes. Evidence SHALL be project-scoped.
- Retrieved content SHALL be treated as untrusted and secrets redacted.

### R4 Hypotheses
- Hypotheses SHALL link supporting and contradicting evidence through `hypothesis_evidence`.
- A hypothesis SHALL NOT cite evidence IDs that do not exist.
- The score SHALL be labelled "investigative score" with a documented formula: supporting weight minus contradicting weight, weighted by source reliability. It SHALL NOT be presented as a probability.
- Graph iterations, timeouts and token budgets SHALL be bounded.

### R5 Model modes
- Default mode `replay` SHALL replay stored real model outputs and label results "recorded run". Mode `live` SHALL require a configured key.

### R6 Report and approval
- The report SHALL be generated only from persisted evidence and hypotheses, citing evidence IDs.
- Proposed external actions SHALL require approval. IF the integration is not configured THEN the result SHALL be "not executed: integration not configured".

### R7 Language-agnostic code analysis
- Analyzers SHALL implement one contract (name, version, language, framework, finding type, summary, file, lines, symbol, commit, evidence refs, limitations). Unsupported languages SHALL return an explicit limitation.
- The core workflow SHALL NOT reference demo fixture names.
