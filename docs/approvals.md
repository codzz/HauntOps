# Approvals and audit

HauntOps never creates a Jira issue or posts an investigation's findings to Slack on its own. Each one is a proposed action that a project owner must approve, or two owners if the project [requires it](#two-approvers). [Slack and email notifications](operations.md#notifications) are different: once someone turns them on, they are sent without an approval for each message, and carry only the incident title, the project, a short text and a link. Everything HauntOps sends is listed in [security.md](security.md#what-leaves-the-host). Running tests in the sandbox stays inside the installation and needs no approval.

## Flow

1. **Propose:** any project member, on the incident page or with `POST /api/v1/incidents/{id}/approvals` (`actionType`: `jira.create_issue` or `slack.notify`, optional `reason`, optional Jira `issueType`, default `Task`). The API builds the payload from the incident and the latest report and stores it. One pending action per type and incident.
2. **Review:** the destination, reason, risk and the exact text are shown on the incident page and on the Approvals page. Demo incidents start with `[DEMO DATA]`. The text says that the investigative score is not a probability. Actions from a demo project, or about a demo incident, start with `[DEMO DATA]`.
3. **Edit (optional):** the person who proposed the action, or an owner, can change its text while it waits. See [Editing the text](#editing-the-text).
4. **Decide:** project owners only. `POST /api/v1/approvals/{id}/approve` (optional `note`) or `/reject` (a `note` is required). Approvals and edits of one action are handled one after the other, so two concurrent approvals cannot both run it.
5. **Execute:** right after the last approval needed, with the project's stored credential, exactly the stored payload:
   - Jira: `POST /rest/api/3/issue` (description in Atlassian Document Format, label `hauntops`). The issue link is recorded.
   - Slack: `POST` to the stored incoming webhook with `{"text": ...}`.

## Editing the text

The person who proposed the action and project owners can change the Slack message, or the Jira issue's title and description, until it is decided: **Edit text** on the card, or `PATCH /api/v1/approvals/{id}` with the `version` you started from and `text` (Slack) or `summary` and `description` (Jira).

- The destination and the Jira issue type cannot be changed. Propose the action again for another destination.
- The same length limits apply: 3000 characters for Slack, 250 and 8000 for Jira.
- Anything that looks like a password or key is replaced, and runs of empty lines are shortened. The card then shows exactly what will be sent.
- Text from demo data must keep its `[DEMO DATA]` label.
- Each edit clears the approvals already given and notifies the people who gave them.
- `approve` takes the `version` that was read. If the text changed since, the API answers 409 and nothing is sent. The version may be left out only while the text was never edited.
- The original text stays visible on the card, and every replaced version is kept in the database. The audit trail records who changed which part and when (`approval.edited`), not the text itself.

## Two approvers

Off by default. An owner turns it on in the project's settings (**Require two approvers**, or `twoApprovers` in `PATCH /api/v1/projects/{id}`).

- Two different owners must approve. Nothing is sent after the first approval.
- Nobody can approve text they wrote: not the person who proposed the action, nor anyone who edited it. Owners among them can still reject it.
- One rejection stops the action, also after a first approval.
- It needs at least two owners whose accounts are active. While it is on, the last two owners cannot leave, be removed or become members.
- With exactly two owners, an owner's own proposal could never get two approvals, so it is refused. A member who is not an owner can propose it. For the same reason, an edit that would leave fewer than two owners able to approve is refused.
- Actions already waiting when it is turned on need two approvals too. Turning it off does not change actions that were waiting under it.
- An approval stops counting if that person is no longer an active owner before the action is sent.
- A failed action that only one person approved, before the setting was on, cannot be tried again. Propose it again.

**What it does not prevent:** any owner can turn the setting off, and then propose and approve a new action alone. Changing the setting is recorded in the audit trail, so check there. HauntOps also cannot tell when one person uses two accounts.

## Outcomes

| Status | Meaning |
|---|---|
| `Executed` | The provider accepted it (Jira 201, Slack 200). |
| `ExecutionFailed` | The provider refused it (its error is recorded), or could not be reached. In the second case the result says it is unknown whether the action took effect. |
| `NotExecuted` | Nothing was sent: the integration is not configured, the key is missing, the credential cannot be decrypted, or the destination is not the one the action was proposed for. The result starts with `not executed:`. |
| `Rejected` | An owner rejected it; nothing was sent. |

A project owner can **Try again** on an action that failed or was not executed (for example after fixing the integration): exactly the same payload is sent once more, recorded as `action.retried` in the audit trail. An action that was executed cannot run again.

An action is only ever sent to the destination it was proposed for: the same Jira site and project, or the same Slack webhook. If the integration was set up or pointed elsewhere after the proposal, propose the action again. A new Jira token for the same site and project does not need a new proposal. Only one request for an action can be waiting for each incident.

No outcome is ever simulated. Each step writes an event to the incident timeline (`approval.requested`, `approval.edited`, `approval.first_approved`, `approval.approved`, `approval.rejected`, `action.executed`, `action.failed`, `action.not_executed`).

## Audit trail

`audit_events` records approvals, decisions and outcomes, integration changes and tests, ingestion token creation and revocation, and webhook secret rotation, with the actor's id and email at that time. Credentials are never recorded.

The table is append-only: a database trigger rejects `UPDATE`, `DELETE` and `TRUNCATE`, so entries cannot be changed even by the application. It has no foreign keys, so deleting a user or project does not rewrite history. Owners read it on the project page or with `GET /api/v1/projects/{id}/audit?beforeId=` (newest first, 100 per page).
