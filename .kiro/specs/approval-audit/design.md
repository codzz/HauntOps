# Approval and audit: design

- `approvals` table: action type, destination, frozen payload JSON, status (Pending, Rejected, Executed, ExecutionFailed, NotExecuted), decider, note, result and external URL.
- Moving out of Pending is one atomic `ExecuteUpdate ... WHERE status = 'Pending'`, so two owners cannot both approve.
- `ActionExecutor` decrypts the credential, sends the frozen payload once (Jira REST API v3 issue create, or the Slack webhook), and stores the outcome. Approval, execution and outcome events are written in the same transaction as the status change.
- `audit_events`: no foreign keys, so records outlive what they describe. A trigger rejects UPDATE, DELETE and TRUNCATE.
- Web: the "Proposed actions" tab on the incident page, the Approvals page with pending and recently decided actions, and the audit card on the project page.

## Tests
- API: `ApprovalTests.cs` (not-executed path, Slack message sent once with the previewed text under two concurrent approvals, Jira link and failure reporting, owner-only decisions and audit reads, isolation, append-only audit entries).
- E2E: propose, inspect the payload, approve without an integration, see `action.not_executed` in the audit trail.
