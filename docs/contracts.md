# Contracts

The JSON Schema files in `contracts/` are the source of truth for data that crosses a process boundary (API, worker, browser). C# and Pydantic types are generated from them. Do not edit generated files.

These are the main schemas; the folder holds the rest, such as the ones for reports, hypotheses, code analysis and sandbox runs.

| Schema | Used for |
|---|---|
| `investigation-job-payload.schema.json` | `investigation_jobs.payload` (API writes, worker reads) |
| `incident-event.schema.json` | Events sent over SignalR and returned by `GET /api/v1/investigations/{id}/events` |
| `triage-output.schema.json` | `agent_runs.output` for the triage agent (worker writes, API and UI read) |
| `log-ingest-request.schema.json` | Body of `POST /api/v1/projects/{id}/logs` (see docs/log-ingestion.md) |
| `log-investigator-output.schema.json` | `agent_runs.output` for the log investigator |
| `evidence-item.schema.json` | Items returned by `GET /api/v1/incidents/{id}/evidence` |

Keep only `*.schema.json` files in `contracts/`; the Python generator reads every file in the folder.

## Regenerate

```powershell
powershell -ExecutionPolicy Bypass -File scripts/generate-contracts.ps1          # regenerate
powershell -ExecutionPolicy Bypass -File scripts/generate-contracts.ps1 -Check   # fail if generated files are stale (CI runs this)
```

Outputs:
- C#: `services/api/HauntOps.Contracts/Generated/Contracts.g.cs` (NJsonSchema 11.3.2, via `tools/contract-codegen`). Each schema gets its own namespace, for example `HauntOps.Contracts.EvidenceItemSchema`, so nested type names cannot collide.
- Python: `services/ai-worker/hauntops_worker/contracts/generated/` (datamodel-code-generator 0.28.5 on Python 3.12, via `uvx`)

The staleness check compares file contents with normalized line endings, so Git's CRLF conversion on Windows does not cause false failures.

## Events and the outbox

Event `type` values are dotted lower-case names. These are the main ones:

| Type | Written by | Payload |
|---|---|---|
| `investigation.queued` | API | `investigationId`, `jobId` |
| `incident.resolved` | API | `resolvedBy`, `note` (no investigation id); `source` instead of a person when an alert resolved it |
| `incident.reopened` | API | `reopenedBy` (no investigation id) |
| `investigation.started` | worker | `attempt`, `maxAttempts`, `modelMode` |
| `agent.started` | worker | `agent`, `agentRunId`, `attempt` |
| `agent.completed` / `agent.unavailable` / `agent.failed` | worker | `agent`, `agentRunId`, `status`, `summary`, `limitations`, `missingInformation`, `modelOrigin`, `evidenceCount` |
| `investigation.retry_scheduled` | worker | `attempt`, `maxAttempts`, `retryInSeconds`, `error` |
| `investigation.failed` | worker | `attempts`, `maxAttempts`, `error` |
| `investigation.completed` | worker | `stagesRun`, `stagesNotYetAvailable`, `note` |
| `incident.created` (source `auto:logs`) | worker (detector) | `detection-created-event.schema.json`: `source`, `detectionRecordId`, `recordCount`, `window` (`start`, `end`, `minutes`), `lookBack`, `messagePattern` (no investigation id) |
| `incident.detection_linked` | worker (detector) | `detection-linked-event.schema.json`: `detectionRecordId`, `recordCount`, `window` (`start`, `end`, `minutes`), `outcome` (`LinkedOpen` or `LinkedResolved`), `messagePattern` (no investigation id) |

`agent.*` events use origin `Recorded` when the model output came from a recorded run, `Demo` when the stage summarised demo data, otherwise `Live`. A stage's evidence rows, its `agent_runs` output and its terminal event are committed in one transaction, and the stage output's `evidenceIds` must match the evidence it wrote.

Rules for anyone who writes an event (API or worker):
1. Insert the `incident_events` row and an `outbox_messages` row (`type = "incident_event.persisted"`, `payload = {"eventId": "<id>"}`) in the same transaction.
2. Never broadcast directly. The API's outbox publisher sends the event to SignalR group `investigation:<id>` after it is committed.
3. Delivery is at least once. Clients de-duplicate by event `id` and order by `sequence`.
4. Set `origin` honestly: `Recorded` for replayed model output, `Demo` for fixture data, `Live` otherwise.

Clients recover after a disconnect with `GET /api/v1/investigations/{id}/events?afterSequence=<last seen>`.
