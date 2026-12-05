# Auto incidents from logs - Design

## Overview

A per-project log detector opens incidents from log records already stored in HauntOps. When a project owner turns it on, a background loop groups the project's error-level records by service and normalised message pattern inside fixed UTC windows; when a group reaches a threshold inside one window it is a Burst, and the detector opens one `auto:logs` incident (or links the burst to an existing one). Turning detection on also runs a one-time look-back scan over records stored before the feature was enabled.

Everything the detector writes is a fact taken from stored records. It calls no model and makes no outbound network call, so enabling it sends nothing off the host in any model mode. It opens and links incidents but never starts an investigation; a person still decides that, exactly as for manual and webhook incidents.

### Key decisions

1. **Detection runs in the Python worker, not an API hosted service.** Three reasons, in order of weight:
   - **R3.2 requires the detector's message normalisation to match the log investigator's `fingerprint()`** (`services/ai-worker/hauntops_worker/agents/log_investigator.py` line ~69). That function and its regexes live in the worker. Running detection in the worker lets both call the *same* function, which is the only way to guarantee the match without duplicating and re-verifying the regexes in C#. The requirement explicitly asks for a shared set of test cases; a shared function is stronger.
   - **Redaction (`safety.redact`) also lives in the worker** and is reused verbatim (R7.8, R14.5).
   - **The worker already owns the "claim per-project work with `FOR UPDATE SKIP LOCKED`, lease it, write evidence/events directly" pattern** (`jobs.py`, `discovery.py`). Detection is the same shape of work and fits the existing loop in `main.py`.

   The steering rule "API owns job/event creation" is about the *investigation job queue and incident lifecycle events the API exposes*. The worker already writes `incident_events` directly through `db.append_event` and its own outbox rows (see `jobs.py`, `docs/contracts.md` "Rules for anyone who writes an event"). Detection events follow that same sanctioned path. The API keeps sole ownership of the **schema and EF Core migrations** (R10.8): every new table, column, index and constraint below is created by an API migration, and the worker only reads and writes rows.

2. **Per-project work is claimed on a `detector_states` row with `FOR UPDATE SKIP LOCKED`**, mirroring job claiming. The row is both the lease (so only one instance processes a project at a time, R10.3) and the resume cursor (R10.2, R6.6). This avoids a second mechanism and reuses a pattern that already has concurrency tests.

3. **Fixed UTC-aligned windows** make the idempotency key deterministic (R3.4, R4.2). The accepted trade-off (a burst straddling a boundary may miss the threshold) is recorded in requirements and in the docs.

4. **Idempotency is enforced by the database, not by the detector reading first.** The incident gets a unique `idempotency_key` (reusing the existing partial unique index on `incidents`), and a new `detection_records` table has a unique constraint on `(project_id, service, message_pattern, window_start)`. Concurrent or repeated runs collide on these constraints and the loser treats the unique violation as "already done" (R4.4, R4.5, R6.8), exactly as `AlertWebhookEndpoints` and `InvestigationEndpoints` already do.

### Out of scope

As stated in requirements: metrics/traces/CI sources, external monitoring adapters, statistical or ML anomaly detection, automatic investigation of detected incidents, and matching bursts to manual or webhook incidents.

### Working-tree note

There is one uncommitted one-line change in `apps/web/src/components/states.tsx` (a dark-mode skeleton tint) that belongs to other work. This design does not depend on it and changes no part of it; the new settings card uses `LoadingBlock`/`ErrorBlock`/`EmptyBlock` through their public props only.

## Glossary

- **Log_Detector**: the worker loop that reads stored log records, finds bursts and opens or links Auto_Incidents.
- **Detection_Settings**: per-project config: enabled, minimum level, threshold, window minutes, look-back hours, cooldown minutes. Table `detection_settings`.
- **Detector_State**: per-project runtime row holding the lease, the resume cursor, the look-back cursor and the status counters. Table `detector_states`.
- **Matching_Record**: a `log_records` row of the project whose level rank is at or above the configured minimum level, in the order trace < debug < info < warn < error < fatal.
- **Message_Pattern**: `log_investigator.fingerprint(message)` = `truncate(normalise(redact(message)), 300)` - the full raw message is redacted first, then ids, numbers, hex and quoted values are replaced by placeholders, then it is truncated to 300 characters. Redacting before the cut keeps a secret that straddles position 300 from being stored in part; the pattern is never redacted again after the cut.
- **Detection_Group**: Matching_Records of one project with the same service name and the same Message_Pattern.
- **Window**: a fixed interval of the configured length aligned to UTC, containing a record's `logged_at`.
- **Burst**: a (Detection_Group, Window) whose Matching_Record count is at least the threshold.
- **Detection_Record**: one `detection_records` row for one Burst, recording the group, window, counts, sample record ids and the incident it opened or linked to, plus an outcome.
- **Auto_Incident**: an `incidents` row with `source = 'auto:logs'`.
- **Look_Back_Scan**: a one-time scan over Matching_Records stored before enabling, covering the look-back period.
- **Cooldown**: the minutes after an Auto_Incident is resolved during which a new Burst of the same group links to it instead of opening a new incident.
- **Redaction**: the existing `safety.redact` replacement of secret-like values with `[REDACTED:kind]`.

## Architecture

```text
Owner (Web) --PUT--> API /detection/settings --writes--> detection_settings + audit_events (one transaction)
                                                   |
Collector / OTLP --> API ingestion --> log_records (unchanged)
                                                   |
Worker loop (main.py) --claim detector_states (FOR UPDATE SKIP LOCKED)-->
    detector.run_cycle():
      read log_records by (project, logged_at) within cursor window, capped
      group by (service, fingerprint(message)) into fixed UTC windows
      for each burst (desc by window): decide Open | Link | Skip(cooldown) | NotOpened(limit)
      write incidents + detection_records + detection_record_logs + incident_events + outbox  (one transaction per burst group commit)
      advance cursor, update detector_states counters
                                                   |
API OutboxPublisher --broadcast--> SignalR (unchanged path)
Web --GET--> API /detection/{settings,status} and /incidents/{id}/detections[/logs]
```

Ownership follows the steering rules:
- **API**: owns all new tables and migrations; owns the settings/status/detection read endpoints, project scoping and membership checks; owns the settings-change audit entry; keeps the outbox publisher and SignalR unchanged.
- **Worker**: reads settings and log records, writes incidents, detection records, link rows and events plus their outbox rows. Never migrates.
- **Web**: calls the API only; renders detected incident text as plain text.

### Where the cycle fits in the worker loop

`main.py` already does, per iteration: dead-letter sweep, discovery sweep, claim a job, else claim a discovery, else sleep. Detection is added as one more step after discovery and before the sleep:

```text
job = claim_next(...)         # unchanged
if job: process ... ; continue
discovery = claim_next_discovery(...)   # unchanged
if discovery: process ... ; continue
project = claim_next_detection(conn, worker_id, lease_seconds, cycle_interval)
if project: run_cycle(conn, project, settings); continue
stop.wait(poll_interval)
```

`claim_next_detection` returns an enabled project whose `next_run_at <= now()` (or whose lease expired), locking its `detector_states` row. This keeps detection on the same single-threaded-per-instance cadence as jobs and discovery and needs no new process or scheduler. Installation knobs (cycle interval 60s, per-cycle caps 20000 records / 30s, 10 new incidents) are worker `Settings` fields read from env, defaulting to the requirement values.

## Components and Interfaces

### API (C#)

New folder `services/api/HauntOps.Api/Detection/`:

- **`DetectionEndpoints.cs`** - maps, under `app.MapGroup("/api/v1/projects/{id:guid}/detection").RequireAuthorization()`:
  - `GET /settings` - any Project_Member. Returns `DetectionSettingsDto` + `DetectorStatusDto` (R1.7). Non-member -> 404 (R1.6). Returns defaults when no row exists (R1.2).
  - `PUT /settings` - Project_Owner only (R1.3-R1.5). 4 KB body limit via `RequestSizeLimitAttribute` (R14.6). Validates ranges and unknown fields with an allow-list exactly like `AlertWebhookEndpoints.Parse` (names each failing field, 400 problem details, R1.4). On a real change, writes the row and one `Audit.Record(...)` entry with the per-field old/new diff in the **same `SaveChanges`** (R2.1); identical settings write nothing (R2.2); audit and settings commit together so an audit failure rolls back the settings (R2.3). Enabling (off->on) sets `detector_states.look_back_due = true` and `next_run_at = now()` so the next claimed cycle starts the look-back (R6.1); disabling leaves existing incidents untouched (R1.8) and sets a flag the cycle observes to stop a running look-back (R6.7).
  - `GET /status` - any Project_Member; returns `DetectorStatusDto` (counters, last error, look-back state). Non-member -> 404.
- **`DetectionReadEndpoints.cs`** - incident-scoped reads (members only; 404 otherwise, R12.3, R14.1):
  - `GET /api/v1/incidents/{id}/detections` - the incident's Detection_Records (ordered newest window first).
  - `GET /api/v1/incidents/{id}/detections/logs` - the matching log records across the incident's detection records, paged with the existing `ListQuery.TryParse` (`skip`/`take`/`sort`/`dir`, default take 50, max 50 per R12.2) and `X-Total-Count` header. Fields: time, level, service, redacted message, record id.
- **`DetectionDtos.cs`** - `DetectionSettingsDto`, `UpdateDetectionSettingsRequest`, `DetectorStatusDto`, `DetectionRecordDto`, `MatchingLogRecordDto`. The matching-log DTO's message is redacted in C# too (a thin port is not wanted; instead the endpoint returns the message the worker already stored redacted - see Data Models note on `detection_record_logs`, which stores nothing, so the API redacts on read using a small shared helper `SecretRedactor` in `HauntOps.Infrastructure/Security/`). See Error Handling for the redaction-reuse decision.
- Registered in `Program.cs`: `app.MapDetectionEndpoints();` and `app.MapDetectionReadEndpoints();`.

Membership/role checks reuse the existing `db.AccessibleProjects(userId)` and the `RoleOf` pattern already copied across endpoints.

### Worker (Python)

New module `services/ai-worker/hauntops_worker/detection.py` (sibling of `discovery.py`):

- `claim_next_detection(conn, worker_id, lease_seconds, cycle_interval) -> ClaimedDetection | None` - `FOR UPDATE SKIP LOCKED` over `detector_states` joined to enabled `detection_settings`, picking `enabled AND (lease_expires_at IS NULL OR lease_expires_at < now()) AND next_run_at <= now()`, setting the lease and returning the settings snapshot and cursors.
- `run_cycle(conn, claimed, settings) -> str` - the detection cycle:
  - Decide the scan: resume the live cursor (records with `logged_at`/`ingested_at` after the cursor) and, if `look_back_due`/look-back running, the look-back cursor. Cap at `max_records` and a wall-clock budget (R10.2).
  - Load Matching_Records (level rank filter in SQL), group by `(service, fingerprint(message))` and assign each to its window (`window_start = epoch_floor(logged_at, window_minutes)`).
  - For each complete (group, window) with count >= threshold, in a deterministic order, apply the decision function below, capped at `max_new_incidents` opens per project per cycle (R4.6).
  - Write per burst, in one transaction: the incident (open) or nothing (link/skip), the `detection_records` row, its `detection_record_logs` links, the `incident.created` or `incident.detection_linked` event via `db.append_event` (which also writes the outbox row), honouring unique-violation as "already done".
  - Advance cursors and write `detector_states` counters; on failure store the redacted error and do **not** advance the cursor (R10.5), set `next_run_at` with bounded backoff (reuse `jobs.backoff_seconds`).
- `fail_exhausted_detections` is not needed: a crashed lease is simply reclaimed when it expires (there is no attempt limit; a cycle is idempotent).
- Pure helpers (no DB), unit- and property-tested:
  - `window_start(logged_at, minutes) -> datetime`
  - `level_rank(level) -> int` and `is_matching(level, minimum) -> bool`
  - `idempotency_key(project_id, service, pattern, window_start) -> str` (e.g. `auto:logs:<sha256(project|service|pattern|window_start_iso)>`)
  - `decide(window_start, latest_auto_incident, cooldown) -> Open | Link(incident_id) | LinkResolved(incident_id)` (R4.1, R5.1-R5.4, R5.6)
  - `build_incident(burst, settings, registered_services, scan_time, is_look_back) -> IncidentDraft` building title/description/severity/origin/service link (R7.2-R7.8, R8.1-R8.2), applying `redact` and the 20000-char cap, and selecting up to 5 sample records.

Pydantic models for cycle input/output live in `detection.py` (type hints everywhere, per coding standards). The detector imports `fingerprint` from `agents.log_investigator` and `redact`/`truncate` from `safety` - the shared code R3.2 and R7.8 require.

Wiring in `main.py`: one new `elif` branch calling `claim_next_detection` then `run_cycle`, guarded like discovery. New `Settings` fields: `detection_cycle_seconds=60`, `detection_max_records=20000`, `detection_cycle_budget_seconds=30`, `detection_max_new_incidents=10`.

### Web (Next.js)

- **`apps/web/src/components/detection-card.tsx`** (new) - "Detect incidents from logs" card on the project page. Renders current settings and status from `GET /projects/{id}/detection/settings`. Owners edit each field; others see it read-only (R11.2, R11.3). Uses only shadcn components already present: `Card`, `Select` (B1 pattern) for minimum level, `Input` for the numeric fields with client-side range validation before sending and API field errors shown via `fieldError` (R11.2), `Button`/`ConfirmButton` with the B4 icon rule (`<Icon aria-hidden data-icon="inline-start" strokeWidth={1.75} />`), tokens only, no browser-default controls, no em-dashes. Turning on uses a `ConfirmButton` whose copy states that the look-back period will be scanned and may open incidents and that no investigation starts automatically (R11.4). Shows loading (`LoadingBlock`), error (`ErrorBlock`), empty ("Detection has not run yet") and `OriginBadge` DEMO DATA states, only API values, no simulated progress (R11.5).
- **`apps/web/src/app/(app)/projects/[id]/page.tsx`** (change) - render `<DetectionCard projectId={p.id} myRole={p.myRole} projectOrigin={p.origin} />` in the main column, after `ServicesCard`, visible to all members (unlike the owner-only `IngestionCard`).
- **`apps/web/src/components/detection-evidence.tsx`** (new) - on the incident detail workspace Summary tab, when `incident.source === "auto:logs"`, lists the incident's detection records and their matching log records (time, level, service, redacted message, id), 50 per record with the total, paged against `GET /incidents/{id}/detections/logs`. Loading/empty/error states; plain-text rendering of all record text (R7.9, R12.2).
- **`apps/web/src/components/incident-workspace.tsx`** (change) - mount `DetectionEvidence` on the Summary tab for `auto:logs` incidents; add a note "Found in logs stored before detection was enabled" when the incident's `incident.created` event payload has `lookBack: true` (R12.4).
- **Source label** - `apps/web/src/lib/event-labels.ts` (or a small `sourceLabel` helper used by `incident-row.tsx`, the incidents table and `incident/[id]/page.tsx`): show `auto:logs` as "Detected from logs" (R12.1). The dashboard already counts and lists every incident regardless of source, so Auto_Incidents appear there with no change (R12.5); only the label and DEMO DATA badge (already wired through `OriginBadge`) are reused.
- **`apps/web/src/lib/types.ts`** (change) - add `DetectionSettings`, `DetectorStatus`, `DetectionRecord`, `MatchingLogRecord` interfaces.

Existing visual rules are followed: quiet cards, shadcn + tokens only, B1 `Select`, B4 icons, DEMO DATA labels, and the four list states.

### Contracts

Two event payload shapes are added. `contracts/incident-event.schema.json` already types `payload` as an open object, so no schema change is strictly required for events to validate. To keep the contract the source of truth and let both sides share types, add two files and document them, then regenerate:

- `contracts/detection-created-event.schema.json` - payload of `incident.created` from the detector: `source` (`auto:logs`), `detectionRecordId`, `recordCount`, `window` (`start`, `end`, `minutes`), `lookBack` (bool). Contains no message text other than the redacted pattern (R13.4).
- `contracts/detection-linked-event.schema.json` - payload of `incident.detection_linked`: `detectionRecordId`, `recordCount`, `window`.

Run `scripts/generate-contracts.ps1` so `Contracts.g.cs` and the Pydantic modules regenerate; CI's `-Check` stays green. `docs/contracts.md` gains two rows in the events table. No change to `log-ingest-request.schema.json` or any ingestion contract.

## Data Models

All created by one new EF Core migration `Detection` in `HauntOps.Infrastructure/Persistence/Migrations/`, with matching entities in `HauntOps.Domain/Entities.cs`, a `LogDetectionOutcome` enum in `Enums.cs`, and `DbSet`s plus `OnModelCreating` config in `HauntOpsDbContext.cs`. `database/schema.sql` is regenerated by `scripts/export-schema.ps1` so worker tests get the tables. Snake-case naming convention applies automatically.

### `detection_settings` (one row per project, created lazily on first PUT)

| Column | Type | Notes |
|---|---|---|
| `project_id` | uuid PK, FK projects cascade | one-to-one |
| `enabled` | bool, default false | R1.1 |
| `minimum_level` | text (`LogSeverity`) | warn/error/fatal only |
| `threshold` | int | 2..10000 |
| `window_minutes` | int | 1..60 |
| `look_back_hours` | int | 0..168 |
| `cooldown_minutes` | int | 0..1440 |
| `updated_at` / `updated_by` | timestamptz / uuid? | for the status/audit |

Absent row = defaults (enabled off, error, 10, 5, 24, 30). The API materialises defaults in the DTO; it inserts a row only when an owner saves.

### `detector_states` (one row per project; lease + cursor + status)

| Column | Type | Notes |
|---|---|---|
| `project_id` | uuid PK, FK projects cascade |  |
| `locked_by` / `lease_expires_at` | text? / timestamptz? | claim lease (R10.3) |
| `next_run_at` | timestamptz, default now() | cadence + backoff |
| `live_cursor_ingested_at` / `live_cursor_id` | timestamptz? / uuid? | resume point over new records (R3.6, R10.2) |
| `look_back_state` | text (`not_started`/`skipped`/`running`/`completed`/`stopped`/`failed`) | R10.7 |
| `look_back_from` / `look_back_cursor_logged_at` / `look_back_cursor_id` | timestamptz? | look-back window and resume (R6.6) |
| `last_run_at` / `last_success_at` | timestamptz? | R10.6 |
| `records_scanned_last` / `records_scanned_total` | bigint | R10.6 |
| `incidents_opened_last` / `incidents_opened_total` | int / bigint | R10.6 |
| `bursts_linked_last` / `bursts_limited_last` | int | R10.6, R4.6 |
| `pending` | bool | more records remained (R10.6) |
| `last_error` / `last_error_at` | text(1000)? / timestamptz? | redacted (R10.5) |
| `look_back_scanned` / `look_back_opened` | bigint / int | R10.7 |

The API creates this row together with the settings row on first enable (or on first GET it can return a synthetic "has not run yet" status without inserting).

### `detection_records` (one row per processed Burst)

| Column | Type | Notes |
|---|---|---|
| `id` | uuid PK |  |
| `project_id` | uuid, FK projects cascade | scoping (R14.1) |
| `incident_id` | uuid?, FK incidents cascade | null only for `not_opened_limit` |
| `service` | text(200) |  |
| `message_pattern` | text(300) | redacted before store |
| `window_start` / `window_end` | timestamptz |  |
| `window_minutes` / `threshold` | int | what applied |
| `record_count` | int |  |
| `highest_level` | text |  |
| `first_logged_at` / `last_logged_at` | timestamptz |  |
| `outcome` | text (`Opened`/`LinkedOpen`/`LinkedResolved`/`NotOpenedLimit`) | `LogDetectionOutcome` |
| `from_look_back` | bool | R6, R12.4 |
| `origin` | text (`DataOrigin`) | matches incident (R8.4) |
| `created_at` | timestamptz |  |

**Unique**: `(project_id, service, message_pattern, window_start)` -> enforces at most one detection per project/group/window (R4.3, R4.4).

### `detection_record_logs` (link table: which stored records formed a burst)

| Column | Type | Notes |
|---|---|---|
| `detection_record_id` | uuid, FK detection_records cascade | PK part |
| `log_record_id` | uuid, FK log_records cascade | PK part |

Composite PK `(detection_record_id, log_record_id)`; index on `log_record_id`. This is the "link table to log records" option rather than storing first/last ids only, because R12.2 must list the matching records (time, level, service, message, id) and page them. The matching-log endpoint joins this table to `log_records` and redacts the message on read. (First/last ids are also denormalised onto `detection_records` for the description and quick display.)

### `incidents` (reuse, no column change)

Auto_Incidents use the existing `source`, `origin`, `idempotency_key`, `occurred_at`, `service_id`, `severity`, `status` columns and the existing partial unique index `(project_id, idempotency_key)`. `idempotency_key = idempotency_key(project, service, pattern, window_start)` (R4.2). No migration needed for incidents.

### `incident_events` (reuse)

`incident.created` and `incident.detection_linked` rows with `investigation_id = null`, written by the worker through `db.append_event` (which also inserts the `incident_event.persisted` outbox row), so the existing `OutboxPublisher` broadcasts them unchanged (R13.1-R13.3).

## Correctness Properties

Property 1: Settings validation accepts exactly the in-range inputs

_For any_ submitted settings body, the API SHALL store it and return success if and only if `minimum_level in {warn, error, fatal}`, `threshold in [2,10000]`, `window_minutes in [1,60]`, `look_back_hours in [0,168]`, `cooldown_minutes in [0,1440]` and the body has no unknown fields; otherwise it SHALL return 400 naming each failing field and leave the stored row unchanged.

**Validates: Requirements 1.3, 1.4**

Property 2: Settings are owner-only and project-scoped

_For any_ caller and project, a non-member SHALL receive 404 for every detection endpoint (identical to an unknown project id), and a member who is not an owner SHALL receive 403 from PUT with the stored settings unchanged.

**Validates: Requirements 1.5, 1.6, 14.1**

Property 3: A settings change writes exactly the matching audit diff in one transaction

_For any_ pair of valid stored and submitted settings, if they differ the API SHALL commit one audit entry whose changed-field map equals the set of fields whose values differ (each with old and new), together with the new settings in the same transaction; if they are identical it SHALL write no audit entry and make no change; and if the audit write fails the settings SHALL remain unchanged.

**Validates: Requirements 2.1, 2.2, 2.3**

Property 4: Matching and windowing are deterministic functions of the records and settings

_For any_ set of log records and settings, a record is counted if and only if its level rank is at least the minimum level's rank; two records share a Detection_Group if and only if they have the same project, exact service and equal `fingerprint(message)`; and each record's window start is the largest multiple of `window_minutes` (from the epoch, UTC) not after its logged time.

**Validates: Requirements 3.1, 3.3, 3.4, 3.8**

Property 5: The detector's pattern equals the log investigator's

_For any_ message string, `detection` SHALL compute the Message_Pattern by calling the same `fingerprint` used by the log investigator, so both produce an identical pattern.

**Validates: Requirements 3.2**

Property 6: Bursts are batch- and run-invariant

_For any_ set of stored records and any partition of them into ingestion batches and per-cycle slices (within the per-cycle caps), the set of (group, window) pairs reaching the threshold, and the incidents and detection records the detector ends with, SHALL be identical to processing all records in a single unbounded cycle; and reprocessing the same records SHALL create no additional incident or detection record.

**Validates: Requirements 3.5, 3.6, 3.7, 4.4, 6.3, 6.6, 6.8, 10.2**

Property 7: One incident per burst under repetition and concurrency

_For any_ Burst, across restarts, retries, a second look-back scan, or two detector instances running at once, the system SHALL end with at most one Auto_Incident and exactly one Detection_Record for that (project, group, window), enforced by the unique constraints, and the losing attempt SHALL report no error.

**Validates: Requirements 4.2, 4.3, 4.5**

Property 8: The open/link/cooldown decision is a pure function of incident state

_For any_ Burst whose group has a latest Auto_Incident with a given status and resolution time, the detector SHALL: link (no new incident) when that incident is Open or Investigating; link to the resolved incident and leave it resolved when the window starts before its resolution time plus cooldown; open a new incident when the window starts at or after that time or when no such incident exists; and it SHALL match only Auto_Incidents, never manual or webhook incidents.

**Validates: Requirements 4.1, 5.1, 5.3, 5.4, 5.6**

Property 9: Linking preserves the incident and records an event

_For any_ link to an existing Auto_Incident, the incident's title, description, severity, status and start time SHALL be unchanged and exactly one `incident.detection_linked` event SHALL be persisted in the same transaction.

**Validates: Requirements 5.2, 13.2**

Property 10: The per-cycle open limit is respected

_For any_ number of qualifying Bursts in one project in one cycle, the detector SHALL open at most `max_new_incidents` (default 10) Auto_Incidents, store a Detection_Record with outcome `NotOpenedLimit` and no incident for each remaining Burst, and report their count in the Detector_Status.

**Validates: Requirements 4.6**

Property 11: Incident content is derived, redacted and bounded

_For any_ Burst, the title SHALL equal the redacted service-plus-pattern truncated to 300 characters; the description SHALL contain the record count, highest level, service, redacted pattern, first and last logged time, window, applied threshold and window length, and up to `min(5, recordCount)` redacted sample excerpts; severity SHALL be Medium/High/Critical for a highest level of warn/error/fatal; the service SHALL be linked if and only if a project service of that exact name exists (with the service table otherwise unchanged); and all stored text SHALL contain no secret-like value and the description SHALL be at most 20000 characters.

**Validates: Requirements 7.2, 7.3, 7.5, 7.7, 7.8, 14.5**

Property 12: Origin is honest and consistent

_For any_ Burst, the Auto_Incident origin SHALL be Demo if the project is Demo or any burst record's origin is not Live, and Live only when the project is Live and every burst record is Live; and the incident's events and Detection_Records SHALL carry that same origin.

**Validates: Requirements 8.1, 8.2, 8.4**

Property 13: Detection starts no investigation

_For any_ detection cycle that opens or links incidents, the `investigations` and `investigation_jobs` tables SHALL be unchanged.

**Validates: Requirements 9.1**

Property 14: Opening persists a created event with the right payload, through the outbox, carrying no raw message text

_For any_ opened Auto_Incident, the detector SHALL persist, in the same transaction as the incident and its Detection_Record, one `incident.created` event whose payload has source `auto:logs`, the Detection_Record id, the record count, the window and the look-back flag, plus its `incident_event.persisted` outbox row; and no detector event payload SHALL contain log message text other than the redacted Message_Pattern.

**Validates: Requirements 13.1, 13.3, 13.4**

Property 15: Look-back scans the right records and dates incidents to the evidence

_For any_ project enabled with look-back hours h > 0, the Look_Back_Scan SHALL consider exactly the Matching_Records stored before enabling whose logged time is at or after (enable time - h), apply the same grouping/threshold/linking/cooldown/limit rules, set each opened incident's start time to the earliest record's logged time, and state in the description that the burst came from logs stored before detection was enabled with the scan time and covered period; when h = 0 it SHALL record "skipped".

**Validates: Requirements 6.1, 6.2, 6.3, 6.4, 6.5**

Property 16: A failed cycle preserves progress and backs off

_For any_ cycle that raises, the detector SHALL not advance the resume cursor, SHALL store the redacted error (at most 1000 characters) and its time in the Detector_Status, and SHALL schedule the next run with bounded exponential backoff.

**Validates: Requirements 10.5**

Property 17: Status counters reflect the cycle

_For any_ completed cycle, the Detector_Status SHALL report last run time, last successful run time, records scanned last and total, incidents opened last and total, bursts linked, bursts not opened for the limit, whether records remained, and the last error, each equal to the values computed for that cycle.

**Validates: Requirements 10.6**

Property 18: Matching-log reads are project-scoped

_For any_ caller, the matching-log-records and detections endpoints SHALL return data only to members of the incident's project and 404 to everyone else; and identical records ingested into two projects SHALL produce one Auto_Incident in each project with no Detection_Record or incident shared between them.

**Validates: Requirements 12.3, 14.2, 14.3**

## Error Handling

- **Settings validation**: an allow-list of known fields plus per-field range checks, returning `Results.ValidationProblem` with one entry per failing field, mirroring `AlertWebhookEndpoints.Parse`. Unknown fields are reported as errors (R1.4). Body over 4 KB is refused by `RequestSizeLimitAttribute` before the handler (R14.6).
- **Authorization**: `RoleOf`/`AccessibleProjects` give 404 for non-members and 403 for non-owner writes, never revealing project existence (R1.5, R1.6, R12.3, R14.1).
- **Audit atomicity**: settings and audit rows are added to the same `DbContext` and saved in one `SaveChanges`; a failure rolls back both (R2.3), the same unit-of-work guarantee `Audit.Record` is designed for.
- **Idempotency collisions**: the worker inserts the incident and detection record and catches the unique-violation (`psycopg` `UniqueViolation`) to treat the burst as already handled, clearing the transaction and continuing - the same shape as `AlertWebhookEndpoints` and `InvestigationEndpoints` do in C# (R4.4, R4.5, R6.8).
- **Lease loss / crash**: every `detector_states` write is guarded by `locked_by = worker_id`; a crashed lease is reclaimed when `lease_expires_at` passes. A cycle is idempotent, so reclaiming never double-counts (the cursor only advances on success).
- **Cycle failure**: caught in `run_cycle`, stored as a redacted, truncated error on `detector_states` without advancing the cursor, with `next_run_at = now() + backoff_seconds(...)` (R10.5). Records are never marked processed on failure.
- **Redaction reuse**: the worker applies `safety.redact` to every piece of text it stores (title, description, pattern, sample excerpts, event payloads) (R7.8, R13.4). Because `detection_record_logs` stores no copy of the message (it links to `log_records`), the matching-log **read** endpoint must also redact. To avoid porting the Python regexes to C#, a single small `SecretRedactor` helper is added in `HauntOps.Infrastructure/Security/` holding the same pattern set, covered by a shared cross-language vector test (the same vectors used for `fingerprint` parity) so the two implementations cannot drift. This is the one place the redaction logic is duplicated, and it is pinned by tests; the alternative (storing redacted copies in the link table) was rejected because it would persist the message text twice and risk showing a stale copy.
- **Untrusted text**: the web app renders all detected incident text as plain React children (no `dangerouslySetInnerHTML`), and a later investigation wraps it with the existing `wrap_untrusted`, so no detector output can inject instructions (R7.9).
- **No egress**: `detection.py` imports no HTTP client and makes no socket call; a test monkeypatches `socket.socket` to fail during a cycle to prove nothing is sent (R14.4).

## Testing Strategy

Tests are added where the matching suites already live. Critical-workflow coverage (auth/isolation, claiming, event ordering, schema validation, redaction) follows the coding-standards list.

### Worker property and unit tests (`services/ai-worker/tests/test_detection.py`, pytest + testcontainers Postgres)

Pure-function property tests (small hand-rolled generators, as the repo uses no Hypothesis):
- window alignment and matching-level filter over random timestamps and levels (Property 4).
- `fingerprint` parity: a shared vector table asserts the detector and log investigator agree, including the requirement example `timeout after 5000ms` / `timeout after 37ms` (Property 5).
- batch/run invariance: generate a record set, process it whole vs. sliced into random batches and per-cycle caps, assert equal bursts, incidents and detection records (Property 6).
- the `decide` function across statuses and window-vs-cooldown offsets (Property 8).
- the per-cycle open limit over random qualifying-burst counts (Property 10).
- `build_incident` content, redaction, truncation, severity and service-link rules, with secret-bearing messages (Property 11, 12).
- idempotency-key determinism and distinctness (Property 7 helper).

DB-backed tests (reusing `conftest.insert_logs`, adding a `seed_detection` helper):
- reprocessing and a second look-back open nothing new (Property 6, 15).
- concurrency: threads with a barrier claim and run one project's cycle; exactly one incident and one detection record, no error on the loser (Property 7), modelled on `test_jobs.test_concurrent_workers_claim_a_job_exactly_once`.
- look-back dates the incident to the earliest record and writes the look-back description; `h = 0` records "skipped" (Property 15).
- a forced failure leaves the cursor and schedules backoff; status counters match after a clean cycle (Property 16, 17).
- opening/linking writes the created/linked event plus its outbox row and no investigation/job (Property 13, 14), checked with the existing `events` helper.
- socket-block test proves no outbound call (R14.4).

### API tests (`services/api/HauntOps.Tests/DetectionTests.cs`, xUnit + `PostgresFixture`)

- settings validation accept/reject with per-field errors and the 4 KB limit (Property 1).
- owner-only PUT (403) and non-member 404 across all detection endpoints; a dedicated cross-project isolation test per new endpoint (Property 2, 18, R14.2), following `AuthAndIsolationTests`.
- audit diff written in one transaction; identical save writes nothing; audit failure rolls back settings (Property 3), following `ApprovalTests`/`Audit` usage.
- matching-log endpoint paging with `ListQuery` and `X-Total-Count`, member-only (Property 18, R12.2).
- `SchemaTests`-style check that the two new contract schemas match the generated types, and the contract/schema staleness scripts stay green.

### Redaction parity

A shared vector file drives both the Python `redact` test and the C# `SecretRedactor` test, so the duplicated redaction cannot drift (Error Handling).

### Web tests (`apps/web/e2e`, Playwright against the demo stack)

- a new `detection.spec.ts`: the owner sees the card with editable controls and the enable confirmation copy; a non-owner sees it read-only; the card shows loading/empty/error and DEMO DATA states (R11.*). An auto-detected demo incident shows "Detected from logs", the DEMO DATA badge, and its detection records with matching log records and the look-back note (R12.*).
- the existing `controls.spec.ts` conventions apply: `noBrowserDefaults` and `expectButtonIcons` must pass on the project detail page and the incident detail page with the new card and panel (B1/B4 rules). The card is added to the button-icon and no-native-control coverage.

### Documentation (R15)

`docs/log-ingestion.md` (or a new `docs/detection.md`) describes the settings, defaults and ranges, the grouping/window rule, severity mapping, cooldown, look-back and per-cycle limits, and states that detection sends nothing off the host and starts no investigation; `docs/security.md` "What leaves the host" gains a line; `README.md` lists detection from stored logs as the third way incidents are created, next to manual entry and the alert webhook.

## Files to create or change

**API (C#)**
- create `services/api/HauntOps.Api/Detection/DetectionEndpoints.cs`
- create `services/api/HauntOps.Api/Detection/DetectionReadEndpoints.cs`
- create `services/api/HauntOps.Api/Detection/DetectionDtos.cs`
- create `services/api/HauntOps.Infrastructure/Security/SecretRedactor.cs`
- change `services/api/HauntOps.Domain/Entities.cs` (add `DetectionSettings`, `DetectorState`, `DetectionRecord`, `DetectionRecordLog`)
- change `services/api/HauntOps.Domain/Enums.cs` (add `LogDetectionOutcome`, `LookBackState`)
- change `services/api/HauntOps.Infrastructure/Persistence/HauntOpsDbContext.cs` (DbSets + config + unique indexes)
- create migration `services/api/HauntOps.Infrastructure/Persistence/Migrations/<timestamp>_Detection.cs` (+ Designer, snapshot update)
- change `services/api/HauntOps.Api/Program.cs` (map the two endpoint groups)

**Worker (Python)**
- create `services/ai-worker/hauntops_worker/detection.py`
- change `services/ai-worker/hauntops_worker/main.py` (claim/run branch)
- change `services/ai-worker/hauntops_worker/config.py` (detection Settings fields)

**Contracts and generated code**
- create `contracts/detection-created-event.schema.json`
- create `contracts/detection-linked-event.schema.json`
- regenerate `services/api/HauntOps.Contracts/Generated/Contracts.g.cs` and `services/ai-worker/hauntops_worker/contracts/generated/*` via `scripts/generate-contracts.ps1`
- regenerate `database/schema.sql` via `scripts/export-schema.ps1`

**Web (TypeScript)**
- create `apps/web/src/components/detection-card.tsx`
- create `apps/web/src/components/detection-evidence.tsx`
- change `apps/web/src/app/(app)/projects/[id]/page.tsx` (mount the card)
- change `apps/web/src/components/incident-workspace.tsx` (mount detection evidence + look-back note)
- change `apps/web/src/components/incident-row.tsx`, `apps/web/src/app/(app)/incidents/page.tsx`, `apps/web/src/app/(app)/incidents/[id]/page.tsx` and/or `apps/web/src/lib/event-labels.ts` (source label "Detected from logs")
- change `apps/web/src/lib/types.ts` (new interfaces)

**Tests**
- create `services/ai-worker/tests/test_detection.py`
- change `services/ai-worker/tests/conftest.py` (detection seed/helpers; extend `insert_logs` if needed)
- create `services/api/HauntOps.Tests/DetectionTests.cs`
- create a shared redaction/fingerprint vector fixture used by both suites
- create `apps/web/e2e/detection.spec.ts`; extend `apps/web/e2e/lists-visual.spec.ts`/`controls.spec.ts` coverage to the new card and panel

**Docs**
- change `docs/log-ingestion.md` (or create `docs/detection.md`), `docs/security.md`, `docs/contracts.md`, `README.md`
