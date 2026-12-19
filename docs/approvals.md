# Approvals and audit

HauntOps never changes anything outside itself on its own. Anything that leaves the installation (a Jira issue, a Slack message) is a proposed action that a project owner must approve. Running tests in the sandbox stays inside the installation and needs no approval.

## Flow

1. **Propose:** any project member, on the incident page or with `POST /api/v1/incidents/{id}/approvals` (`actionType`: `jira.create_issue` or `slack.notify`, optional `reason`, optional Jira `issueType`, default `Task`). The API builds the payload from the incident and the latest report and stores it. One pending action per type and incident.
2. **Review:** the destination, reason, risk and the exact text are shown on the incident page and on the Approvals page. Demo incidents start with `[DEMO DATA]`. The text says that the investigative score is not a probability. Actions from a demo project, or about a demo incident, start with `[DEMO DATA]`.
3. **Decide:** project owners only. `POST /api/v1/approvals/{id}/approve` (optional `note`) or `/reject` (a `note` is required). The move out of Pending is a single conditional update, so two concurrent approvals cannot both run the action.
4. **Execute:** right after approval, with the project's stored credential, exactly the stored payload:
   - Jira: `POST /rest/api/3/issue` (description in Atlassian Document Format, label `hauntops`). The issue link is recorded.
   - Slack: `POST` to the stored incoming webhook with `{"text": ...}`.

## Outcomes

| Status | Meaning |
|---|---|
| `Executed` | The provider accepted it (Jira 201, Slack 200). |
| `ExecutionFailed` | The provider refused it (its error is recorded), or could not be reached. In the second case the result says it is unknown whether the action took effect. |
| `NotExecuted` | Nothing was sent: the integration is not configured, the key is missing, the credential cannot be decrypted, or the destination is not the one the action was proposed for. The result starts with `not executed:`. |
| `Rejected` | An owner rejected it; nothing was sent. |

A project owner can **Try again** on an action that failed or was not executed (for example after fixing the integration): exactly the same payload is sent once more, recorded as `action.retried` in the audit trail. An action that was executed cannot run again.

An action is only ever sent to the destination it was proposed for: the same Jira site and project, or the same Slack webhook. If the integration was set up or pointed elsewhere after the proposal, propose the action again. A new Jira token for the same site and project does not need a new proposal. Only one request for an action can be waiting for each incident.

No outcome is ever simulated. Each step writes an event to the incident timeline (`approval.requested`, `approval.approved`, `approval.rejected`, `action.executed`, `action.failed`, `action.not_executed`).

## Audit trail

`audit_events` records approvals, decisions and outcomes, integration changes and tests, ingestion token creation and revocation, and webhook secret rotation, with the actor's id and email at that time. Credentials are never recorded.

The table is append-only: a database trigger rejects `UPDATE`, `DELETE` and `TRUNCATE`, so entries cannot be changed even by the application. It has no foreign keys, so deleting a user or project does not rewrite history. Owners read it on the project page or with `GET /api/v1/projects/{id}/audit?beforeId=` (newest first, 100 per page).
