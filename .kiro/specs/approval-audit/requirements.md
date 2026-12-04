# Approval and audit: requirements

## Introduction
Nothing outside HauntOps changes without a person approving the exact action. Every step is recorded. Covers Task 20.

## Requirements

### R1 Proposals
- Members SHALL propose a Jira issue or a Slack message for an incident.
- The system SHALL build the payload on the server and freeze it. The approval SHALL show exactly what will be sent and where.
- Actions from a demo project SHALL be labelled `[DEMO DATA]` in the payload.

### R2 Decisions
- Only project owners SHALL approve or reject. A proposal SHALL be decided at most once, even under concurrent requests.
- WHEN an approved action's integration is not configured THEN the system SHALL record "not executed: integration not configured" and send nothing.
- WHEN execution fails THEN the system SHALL record the failure and SHALL NOT retry by itself.

### R3 Audit
- Proposals, decisions, executions and changes to integrations and ingestion credentials SHALL be written to an audit trail with actor, time, payload and result.
- The audit trail SHALL be append-only: updates and deletes SHALL be refused by the database.
- Only the project's owners SHALL read its audit trail. Other members SHALL get 403, and users outside the project SHALL get 404.
