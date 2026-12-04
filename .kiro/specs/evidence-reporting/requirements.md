# Evidence and reporting: requirements

## Introduction
Evidence is the unit every conclusion points to. Reports are built only from stored evidence and hypotheses. Covers the evidence model of Task 6 and Tasks 15 and 16.

## Requirements

### R1 Evidence records
- Every important finding SHALL be stored as evidence with type, title, summary, source reference, original timestamp, collection timestamp, excerpt, reliability and reliability notes.
- Evidence SHALL belong to one project and one investigation, and every read SHALL check the caller's access to that project.
- Excerpts SHALL have secret-like values redacted before they are stored.
- Evidence from demo or recorded sources SHALL carry that origin and be labelled in the UI.

### R2 Search
- Users SHALL search incidents and evidence by words, including other forms of the same word.
- Results SHALL only include projects the caller can access, and SHALL mark the matched words.

### R3 Report
- WHEN an investigation finishes THEN the system SHALL assemble a report from stored records only: summary, timeline, leading hypothesis, alternatives, evidence references, limitations and next steps.
- Every fact in the report SHALL cite an evidence reference that exists.
- WHEN no model wrote the report THEN the report SHALL say so.
- Users SHALL download the report as Markdown.
