# Implementation Plan: Auto incidents from logs

## Overview

The work lands in seven top-level tasks. Each of tasks 1 to 6 is one commit, and the app builds after each. The order follows the ownership rules: contracts first, then the schema the API owns, then the API endpoints, then the worker that writes detection rows, then the web app, then the docs. Task 7 is the only task that runs the full test suites.

Testing rule for this spec (user preference): tasks 1 to 6 write their tests but run only quick checks. Those are `dotnet build services/api/HauntOps.sln` for C#; `uvx ruff check hauntops_worker tests` and `uv run python -m compileall -q hauntops_worker tests` in `services/ai-worker` for Python; `npx tsc --noEmit` and `npx eslint src e2e` in `apps/web` for the web app; and `pwsh -File scripts/generate-contracts.ps1 -Check` for contracts. `dotnet test`, `uv run pytest`, Playwright, `npm run build` and Docker Compose are not run before task 7. Ruff is not a dev dependency in `services/ai-worker/pyproject.toml`, so `uv run ruff check` fails there; `uvx ruff check` runs the same check without changing dependencies. Mypy is not configured, so it is not run.

Staging rule: each commit stages only its own files by name. Leave out the uncommitted `apps/web/src/components/states.tsx` change and the untracked `apps/web/video/`, `docs/video/`, root `controls.spec.ts` and `services/api/HauntOps.Tests/TestResults/`.

Test conventions: the repository has no Hypothesis or FsCheck, so property tests use seeded hand-rolled generators (Python: `random.Random(seed)` over a fixed seed list, seed printed on failure; C#: `[Theory]` + `MemberData` over fixed seeds with `new Random(seed)`). Shared vectors live in `testdata/detection-vectors.json` next to the existing `testdata/secret-protector-v1.json`.

## Tasks

- [x] 1. Contracts for detector event payloads (one commit)
  - **Quick checks only (user preference)**: this task writes its tests but runs only `pwsh -File scripts/generate-contracts.ps1 -Check`, `dotnet build services/api/HauntOps.sln`, and in `services/ai-worker` `uvx ruff check hauntops_worker tests` and `uv run python -m compileall -q hauntops_worker tests`. It does not run `dotnet test` or `uv run pytest`; task 7 runs them.
  - _Requirements: 13.1, 13.2, 13.4_

  - [x] 1.1 Add the two event payload schemas and regenerate types
    - Create `contracts/detection-created-event.schema.json`: payload of `incident.created` written by the detector with `source` (const `auto:logs`), `detectionRecordId` (uuid), `recordCount` (integer >= 1), `window` (`start`, `end` date-time, `minutes` 1..60), `lookBack` (boolean), `messagePattern` (string, max 300, the redacted Message_Pattern); `additionalProperties: false` so no other message text can be added
    - Create `contracts/detection-linked-event.schema.json`: payload of `incident.detection_linked` with `detectionRecordId`, `recordCount`, `window`, `outcome` (`LinkedOpen` or `LinkedResolved`), `messagePattern`; `additionalProperties: false`
    - Follow the style of the existing `contracts/*.schema.json` files (`$schema`, `$id`, `title`, `description`)
    - Run `pwsh -File scripts/generate-contracts.ps1` to regenerate `services/api/HauntOps.Contracts/Generated/Contracts.g.cs` and `services/ai-worker/hauntops_worker/contracts/generated/*`; do not hand-edit generated files
    - Add two rows to the events table in `docs/contracts.md` (type, writer "worker (detector)", payload schema, `investigationId` null)
    - _Requirements: 13.1, 13.2, 13.4_

  - [x] 1.2 Write contract tests for the payload schemas (written, not run)
    - In `services/api/HauntOps.Tests/SchemaTests.cs`, add cases that a sample created and linked payload validate, and that a payload with an extra `message` field or a missing `detectionRecordId` is rejected
    - In `services/ai-worker/tests/test_detection.py` (new file, contract section), validate the same samples with `jsonschema` against the two schemas, and check that the generated Pydantic models parse them
    - _Requirements: 13.1, 13.2, 13.4_

  - [x] 1.3 Run the quick checks and commit
    - Run the quick checks listed in task 1; fix any failure before committing
    - Commit only the two schemas, the regenerated files, `docs/contracts.md` and the test changes
    - _Requirements: 13.1, 13.2_

- [x] 2. Domain entities, EF configuration, migration and schema export (one commit)
  - **Quick checks only (user preference)**: this task writes its tests but runs only `dotnet build services/api/HauntOps.sln` and the schema export. It does not run `dotnet test`; task 7 runs it and the `-Check` scripts.
  - _Requirements: 1.1, 1.2, 4.2, 4.3, 10.8_

  - [x] 2.1 Add entities and enums
    - `services/api/HauntOps.Domain/Entities.cs`: add `DetectionSettings`, `DetectorState`, `DetectionRecord` and `DetectionRecordLog` with the columns in design "Data Models"
    - `services/api/HauntOps.Domain/Enums.cs`: add `LogDetectionOutcome` (`Opened`, `LinkedOpen`, `LinkedResolved`, `NotOpenedLimit`) and `LookBackState` (`NotStarted`, `Skipped`, `Running`, `Completed`, `Stopped`, `Failed`); store both as text like the existing enums
    - `DetectorState` also needs `look_back_due` (bool) and `look_back_until` (timestamptz?, the moment of enabling). The design text uses them in `PUT /settings` and the cycle, but its `detector_states` table omits them. Stopping on disable reads `detection_settings.enabled`, so no extra stop column is added
    - Add `bursts_linked_total` and `bursts_limited_total` (bigint) next to the `_last` counters so the status can show totals for linked and limited bursts as well
    - _Requirements: 1.1, 1.2, 6.7, 10.6, 10.7_

  - [x] 2.2 Configure the DbContext and add the migration
    - `services/api/HauntOps.Infrastructure/Persistence/HauntOpsDbContext.cs`: `DbSet`s; one-to-one PK/FK to `projects` with cascade for `detection_settings` and `detector_states`; `detection_records` FK to projects (cascade) and to incidents (cascade, nullable); `detection_record_logs` composite PK `(detection_record_id, log_record_id)`, FKs cascade, index on `log_record_id`
    - Unique index on `detection_records (project_id, service, message_pattern, window_start)` (R4.3); index on `detection_records (incident_id)`; index on `detector_states (next_run_at)` for claiming
    - Max lengths: `service` 200, `message_pattern` 300, `last_error` 1000
    - Confirm the existing partial unique index on `incidents (project_id, idempotency_key)` covers the detector key; add no incident column
    - Add the migration with `dotnet ef migrations add Detection` (project `HauntOps.Infrastructure`, startup `HauntOps.Api`); no manual SQL
    - Regenerate `database/schema.sql` with `pwsh -File scripts/export-schema.ps1` so worker tests get the new tables
    - _Requirements: 4.2, 4.3, 10.8, 14.1_

  - [x] 2.3 Write schema constraint tests (written, not run)
    - In a new `services/api/HauntOps.Tests/DetectionTests.cs` using `PostgresFixture` and `fixture.CreateDbContext()`: inserting two `detection_records` with the same project, service, pattern and window start fails with a unique violation; the same values in two different projects both succeed; two incidents with the same `idempotency_key` in one project fail
    - Deleting a project removes its settings, state, detection records and links
    - _Requirements: 4.2, 4.3, 3.8_

  - [x] 2.4 Run the quick checks and commit
    - Run `dotnet build services/api/HauntOps.sln`; fix any failure before committing
    - Commit only the entity, enum, DbContext, migration (with Designer and snapshot), `database/schema.sql` and test changes
    - _Requirements: 10.8_

- [x] 3. API: settings, status, detection reads, SecretRedactor and isolation tests (one commit)
  - **Quick checks only (user preference)**: this task writes its tests but runs only `dotnet build services/api/HauntOps.sln`. It does not run `dotnet test`; task 7 runs it.
  - _Requirements: 1.1-1.8, 2.1-2.3, 6.1, 6.7, 10.6, 10.7, 12.2, 12.3, 14.1, 14.2, 14.6_

  - [x] 3.1 Add DTOs and the settings and status endpoints
    - Create `services/api/HauntOps.Api/Detection/DetectionDtos.cs`: `DetectionSettingsDto`, `UpdateDetectionSettingsRequest`, `DetectorStatusDto`, `DetectionRecordDto` (includes `fromLookBack`, `outcome`, window, counts, highest level, first and last logged time, origin), `MatchingLogRecordDto`
    - Create `services/api/HauntOps.Api/Detection/DetectionEndpoints.cs` under `/api/v1/projects/{id:guid}/detection`, `RequireAuthorization()`:
      - `GET /settings`: any member; settings plus status; defaults (off, error, 10, 5, 24, 30) when no row exists; a synthetic "has not run yet" status without inserting
      - `PUT /settings`: owners only (403 for other members, 404 for non-members via `AccessibleProjects`); `RequestSizeLimit(4096)`; allow-list parse like `AlertWebhookEndpoints.Parse`, 400 `ValidationProblem` naming every failing or unknown field; ranges warn/error/fatal, 2..10000, 1..60, 0..168, 0..1440
      - On a real change: upsert the settings row and one `Audit.Record(...)` entry with actor id, actor email, project id and old/new per changed field, in the same `SaveChanges`; identical settings write nothing
      - Off to on: upsert `detector_states` with `look_back_due = true`, `look_back_until = now`, `look_back_state = NotStarted`, `next_run_at = now`; on to off: change no incident
      - `GET /status`: any member; `DetectorStatusDto`; 404 for non-members
    - Map with `app.MapDetectionEndpoints();` in `services/api/HauntOps.Api/Program.cs`, next to `MapAlertWebhookEndpoints`
    - _Requirements: 1.1, 1.2, 1.3, 1.4, 1.5, 1.6, 1.7, 1.8, 2.1, 2.2, 2.3, 6.1, 10.6, 10.7, 14.1, 14.6_

  - [x] 3.2 Add the incident-scoped detection reads
    - Create `services/api/HauntOps.Api/Detection/DetectionReadEndpoints.cs`:
      - `GET /api/v1/incidents/{id}/detections`: the incident's detection records, newest window first, filtered by `AccessibleProjects(userId)` on both the incident and the records; 404 otherwise
      - `GET /api/v1/incidents/{id}/detections/logs?detectionRecordId=`: joins `detection_record_logs` to `log_records`, paged with `ListQuery.TryParse` (default and max take 50), `X-Total-Count` header; fields time, level, service, redacted message, record id
    - Map with `app.MapDetectionReadEndpoints();` in `Program.cs`
    - _Requirements: 12.2, 12.3, 14.1_

  - [x] 3.3 Add `SecretRedactor` and the shared vectors
    - Create `services/api/HauntOps.Infrastructure/Security/SecretRedactor.cs` with the same pattern set and `[REDACTED:kind]` markers as `services/ai-worker/hauntops_worker/safety.py` `redact`; the matching-log endpoint redacts each message on read
    - Create `testdata/detection-vectors.json` with two sections: `redaction` (input, expected) and `fingerprint` (input, expected pattern), including `timeout after 5000ms` and `timeout after 37ms` giving one pattern
    - Fill the expected values by running the Python `redact` and `fingerprint` once (a one-off command, not a test run) so the vectors record the existing behaviour
    - _Requirements: 7.8, 14.5, 3.2_

  - [x] 3.4 Write property test for settings validation (written, not run)
    - **Property 1: Settings validation accepts exactly the in-range inputs**
    - Seeded generator over in-range, boundary (min-1, min, max, max+1) and out-of-range values per field plus random unknown fields; 400 names exactly the failing fields; stored row unchanged after a 400; a body over 4 KB is refused
    - **Validates: Requirements 1.3, 1.4, 14.6**

  - [x] 3.5 Write property test for owner-only, project-scoped settings (written, not run)
    - **Property 2: Settings are owner-only and project-scoped**
    - Non-member gets 404 on `GET /settings`, `PUT /settings` and `GET /status`, identical to a random unknown project id; a Member (not Owner) gets 403 on PUT and the row is unchanged
    - **Validates: Requirements 1.5, 1.6, 14.1**

  - [x] 3.6 Write property test for the audit diff (written, not run)
    - **Property 3: A settings change writes exactly the matching audit diff in one transaction**
    - For seeded pairs of valid stored and submitted settings: changed-field map equals the set of differing fields with old and new; identical saves write no audit entry and no change; a forced audit failure (for example a `SaveChanges` interceptor that throws on `AuditEvent`) leaves the settings unchanged
    - **Validates: Requirements 2.1, 2.2, 2.3**

  - [x] 3.7 Write cross-project isolation tests for every new endpoint (required, written, not run)
    - **Property 18: Matching-log reads are project-scoped** (API half)
    - Following `AuthAndIsolationTests`: a member of project A gets 404 for project B's `GET/PUT /detection/settings`, `GET /detection/status`, `GET /incidents/{id}/detections` and `GET /incidents/{id}/detections/logs`, including a `detectionRecordId` from B passed with an incident id from A; members of B get their data; `X-Total-Count` and paging work for 120 linked records
    - **Validates: Requirements 12.3, 14.1, 14.2**

  - [x] 3.8 Write the C# redaction parity test (written, not run)
    - `SecretRedactor` output equals the `redaction` vectors in `testdata/detection-vectors.json`; the matching-log endpoint returns redacted messages for a seeded secret-bearing record
    - _Requirements: 7.8, 14.5_

  - [x] 3.9 Run the quick checks and commit
    - Run `dotnet build services/api/HauntOps.sln`; fix any failure before committing
    - Commit only the Detection folder, `SecretRedactor.cs`, `Program.cs`, `testdata/detection-vectors.json` and the test changes
    - _Requirements: 14.2_

- [x] 4. Worker: detector loop, grouping, decisions, idempotent writes, look-back and status (one commit)
  - **Quick checks only (user preference)**: this task writes its tests but runs only, in `services/ai-worker`, `uvx ruff check hauntops_worker tests` and `uv run python -m compileall -q hauntops_worker tests`. It does not run `uv run pytest`; task 7 runs it.
  - _Requirements: 1.8, 3.1-3.8, 4.1-4.6, 5.1-5.6, 6.1-6.8, 7.1-7.8, 8.1, 8.2, 8.4, 9.1, 9.3, 10.1-10.7, 13.1-13.4, 14.1, 14.3-14.5_

  - [x] 4.1 Add pure helpers in `detection.py`
    - Create `services/ai-worker/hauntops_worker/detection.py` with Pydantic models for the claimed work, bursts, drafts and cycle result, and type hints everywhere
    - `level_rank`, `is_matching` (trace < debug < info < warn < error < fatal); `window_start(logged_at, minutes)` as the epoch-aligned UTC floor
    - `pattern(message)` that calls `agents.log_investigator.fingerprint` directly (no copy of its regexes); `fingerprint` redacts the full raw message with `safety.redact` before it normalises and truncates to 300, and its result is never redacted again
    - `idempotency_key(project_id, service, pattern, window_start)` as `auto:logs:<sha256(project|service|pattern|window_start_iso)>`
    - `decide(window_start, latest_auto_incident, cooldown)` returning `Open`, `LinkOpen(id)` or `LinkResolved(id)`; a reopened incident counts as open
    - `build_incident(...)`: title `redact(service) + ": " + pattern` truncated to 300; description with count, highest level, service, pattern, first and last time, window, threshold and window length, up to 5 sample ids with excerpts `truncate(redact(message), 300)` (each untrusted piece is redacted whole and then cut; the assembled title and description are not redacted again), the "created automatically from stored log records, no model used, not investigated" statement, the look-back statement with scan time and covered period when `is_look_back`, and the "service not registered in the project" line when no exact service name matches; capped at 20,000 characters; severity warn/error/fatal to Medium/High/Critical; origin Demo if the project is Demo or any record is not Live, else Live; source `auto:logs`
    - _Requirements: 3.1, 3.2, 3.3, 3.4, 4.2, 5.1, 5.3, 5.4, 5.5, 5.6, 6.4, 6.5, 7.1, 7.2, 7.3, 7.4, 7.5, 7.6, 7.7, 7.8, 8.1, 8.2_

  - [x] 4.2 Add the claim and the cycle
    - `claim_next_detection(conn, worker_id, lease_seconds)`: `FOR UPDATE SKIP LOCKED` over `detector_states` joined to `detection_settings` where `enabled`, the lease is free or expired and `next_run_at <= now()`; sets `locked_by`, `lease_expires_at`; returns a settings snapshot and cursors. Create the `detector_states` row if an enabled project has none (`INSERT ... ON CONFLICT DO NOTHING`)
    - `run_cycle`: read Matching_Records by project with the level filter in SQL, ordered by `(ingested_at, id)` after the live cursor, capped at `detection_max_records` and `detection_cycle_budget_seconds`
    - For every (service, pattern, window) touched by the slice, recount the whole window in SQL across all stored Matching_Records, so batches and slices are counted together; process bursts in a deterministic order (window start, service, pattern)
    - Look-back: when `look_back_due`, set state `Running` (or `Skipped` with "skipped: look-back is 0" when hours is 0) and scan `logged_at` in `[look_back_until - hours, look_back_until)` with its own `(logged_at, id)` cursor, resuming across cycles; mark `from_look_back`; set `Completed` at the end; set `Stopped` and stop when `detection_settings.enabled` reads false at the start of a cycle or between bursts
    - Per burst, one transaction: skip if a `detection_records` row exists; else apply `decide` against the latest Auto_Incident of the group (only `source = 'auto:logs'`); insert the incident (Open, `occurred_at` = earliest record time, `service_id` on exact name match) or nothing; insert the detection record and its `detection_record_logs` rows; append `incident.created` or `incident.detection_linked` via `db.append_event`; on `psycopg.errors.UniqueViolation` roll back that burst and treat it as already done, with no error recorded
    - Open at most `detection_max_new_incidents` per project per cycle; store each further burst as `NotOpenedLimit` with no incident and count it
    - Linking never updates the incident row
    - Widen `db.append_event` to accept `investigation_id: uuid.UUID | None` (existing callers unchanged)
    - On success advance cursors and write all status counters, `pending`, `last_run_at`, `last_success_at`, `next_run_at = now + cycle_seconds`, release the lease; on failure keep cursors, store `truncate(redact(str(error)), 1000)` and time, `next_run_at = now + jobs.backoff_seconds(...)`, release the lease
    - Every query filters by `project_id`; the module imports no HTTP client
    - _Requirements: 1.8, 3.5, 3.6, 3.7, 3.8, 4.1, 4.3, 4.4, 4.5, 4.6, 5.1, 5.2, 5.3, 5.4, 6.1, 6.2, 6.3, 6.6, 6.7, 6.8, 8.4, 10.2, 10.3, 10.4, 10.5, 10.6, 10.7, 13.1, 13.2, 13.3, 13.4, 14.1, 14.4, 14.5_

  - [x] 4.3 Wire the loop and settings
    - `services/ai-worker/hauntops_worker/config.py`: `detection_cycle_seconds=60`, `detection_max_records=20000`, `detection_cycle_budget_seconds=30`, `detection_max_new_incidents=10`, read from env like the existing fields
    - `services/ai-worker/hauntops_worker/main.py`: after the discovery claim and before the sleep, claim a detection and run one cycle, guarded like discovery; no investigation or job is created
    - Add the four env names to `.env.example` with their defaults
    - _Requirements: 9.1, 9.3, 10.1, 10.2_

  - [x] 4.4 Add test helpers (written, not run)
    - `services/ai-worker/tests/conftest.py`: `seed_detection(conn, project_id, **settings)` that inserts settings and state rows the way the API does, `detection_rows(conn, project_id)` and `incident_events_for(conn, incident_id)`; reuse `insert_logs`, extending it only if it lacks `ingested_at` or `logged_at` control
    - _Requirements: 14.1_

  - [x] 4.5 Write property test for matching and windowing (written, not run)
    - **Property 4: Matching and windowing are deterministic functions of the records and settings**
    - Seeded random timestamps, levels, services and messages: counted iff rank >= minimum; same group iff same project, exact service and equal pattern; window start is the largest multiple of the window not after the logged time, including exact boundaries
    - **Validates: Requirements 3.1, 3.3, 3.4, 3.8**

  - [x] 4.6 Write property test for normalisation parity (required, written, not run)
    - **Property 5: The detector's pattern equals the log investigator's**
    - For every `fingerprint` vector in `testdata/detection-vectors.json` and for seeded random messages with ids, numbers, hex and quoted values, `detection.pattern(m)` equals `log_investigator.normalise(redact(m))` truncated to 300 and the vector's expected value; `timeout after 5000ms` and `timeout after 37ms` give one pattern; assert `detection` references `log_investigator.fingerprint` itself (no copy)
    - Python half of redaction parity: `safety.redact` equals the `redaction` vectors
    - **Validates: Requirements 3.2, 7.8**

  - [x] 4.7 Write property test for batch and run invariance (required, written, not run)
    - **Property 6: Bursts are batch- and run-invariant**
    - Seeded record sets processed whole versus split into random ingestion batches and small per-cycle caps; equal bursts, incidents and detection records; a window reaching the threshold only after a later batch becomes a burst; below threshold opens nothing; a second run and a second look-back create nothing new
    - **Validates: Requirements 3.5, 3.6, 3.7, 4.4, 6.3, 6.6, 6.8, 10.2**

  - [x] 4.8 Write property test for idempotency under concurrency (required, written, not run)
    - **Property 7: One incident per burst under repetition and concurrency**
    - Modelled on `test_jobs.test_concurrent_workers_claim_a_job_exactly_once`: two threads with a barrier run the same burst (once through the lease, once bypassing it to hit the constraints); exactly one incident and one detection record, the loser records no `last_error`; `idempotency_key` is deterministic and distinct across seeded inputs
    - **Validates: Requirements 4.2, 4.3, 4.5, 10.3**

  - [x] 4.9 Write property test for the open/link/cooldown decision (written, not run)
    - **Property 8: The open/link/cooldown decision is a pure function of incident state**
    - Seeded statuses (Open, Investigating, Resolved, reopened) and window offsets around resolution plus cooldown (before, equal, after); a manual or webhook incident of the same text is never matched
    - **Validates: Requirements 4.1, 5.1, 5.3, 5.4, 5.5, 5.6**

  - [x] 4.10 Write property test for linking (written, not run)
    - **Property 9: Linking preserves the incident and records an event**
    - After a link, title, description, severity, status and `occurred_at` are byte-equal to before; exactly one `incident.detection_linked` event and its outbox row exist for the new detection record
    - **Validates: Requirements 5.2, 13.2**

  - [ ]* 4.11 Write property test for the per-cycle open limit (written, not run)
    - **Property 10: The per-cycle open limit is respected**
    - Seeded counts of qualifying bursts from 0 to 25: opened = min(n, 10), the rest `NotOpenedLimit` with no incident, `bursts_limited_last` equals the remainder
    - **Validates: Requirements 4.6**

  - [x] 4.12 Write property test for incident content and redaction (written, not run)
    - **Property 11: Incident content is derived, redacted and bounded**
    - Seeded bursts with secret-bearing messages (vectors from `testdata/detection-vectors.json`), long messages and 1 to 50 records: title and description rules, `min(5, count)` samples, severity mapping, service link only on exact name match with `project_services` unchanged, no secret in any stored text, description <= 20,000
    - **Validates: Requirements 7.2, 7.3, 7.4, 7.5, 7.7, 7.8, 14.5**

  - [x] 4.13 Write property test for origin (written, not run)
    - **Property 12: Origin is honest and consistent**
    - Seeded project origins and record origin mixes; incident, detection record and event origins all equal the rule's result
    - **Validates: Requirements 8.1, 8.2, 8.4**

  - [x] 4.14 Write property test for events and no investigation (written, not run)
    - **Property 13: Detection starts no investigation** and **Property 14: Opening persists a created event with the right payload, through the outbox, carrying no raw message text**
    - `investigations` and `investigation_jobs` row counts unchanged by a cycle; each opened incident has one `incident.created` event whose payload validates against `contracts/detection-created-event.schema.json`, has `source = auto:logs`, and contains no raw sample message; each event has an `incident_event.persisted` outbox row
    - **Validates: Requirements 9.1, 13.1, 13.3, 13.4**

  - [x] 4.15 Write property test for look-back (written, not run)
    - **Property 15: Look-back scans the right records and dates incidents to the evidence**
    - Records inside, at the edge of and outside `[enable - h, enable)`; opened incidents start at the earliest record; description has the look-back statement; h = 0 gives `Skipped`; disabling mid-scan gives `Stopped` within one cycle
    - **Validates: Requirements 6.1, 6.2, 6.4, 6.5, 6.7**

  - [x] 4.16 Write property test for failure and backoff (written, not run)
    - **Property 16: A failed cycle preserves progress and backs off**
    - Inject a failure (for example monkeypatch `build_incident` to raise with a secret in the message): cursor unchanged, `last_error` redacted and <= 1,000, `next_run_at` follows `backoff_seconds`, and a later clean cycle processes the same records
    - **Validates: Requirements 10.5**

  - [ ]* 4.17 Write property test for status counters (written, not run)
    - **Property 17: Status counters reflect the cycle**
    - After seeded clean cycles, every counter and `pending` equals the values computed from the seeded data
    - **Validates: Requirements 10.6, 10.7**

  - [x] 4.18 Write two-project isolation and no-egress tests (required, written, not run)
    - **Property 18: Matching-log reads are project-scoped** (worker half)
    - Identical records ingested into two projects produce one Auto_Incident in each, with no detection record, link row or incident shared; a cycle for project A reads no row of project B
    - Monkeypatch `socket.socket` to raise during a cycle; the cycle succeeds, proving no outbound call
    - **Validates: Requirements 3.8, 14.1, 14.3, 14.4**

  - [x] 4.19 Run the quick checks and commit
    - In `services/ai-worker`: `uvx ruff check hauntops_worker tests` and `uv run python -m compileall -q hauntops_worker tests`; fix any failure before committing
    - Commit only `detection.py`, `db.py`, `config.py`, `main.py`, `.env.example` and the test changes
    - _Requirements: 10.8_

- [x] 5. Web: settings card, source label, matching records panel and dashboard (one commit)
  - **Quick checks only (user preference)**: this task writes its tests but runs only, in `apps/web`, `npx tsc --noEmit` and `npx eslint src e2e`. It does not run `npm run build`, Docker Compose or Playwright; task 7 runs them.
  - _Requirements: 7.9, 8.3, 9.2, 11.1-11.5, 12.1, 12.2, 12.4, 12.5_

  - [x] 5.1 Add types and the source label
    - `apps/web/src/lib/types.ts`: `DetectionSettings`, `DetectorStatus`, `DetectionRecord`, `MatchingLogRecord`
    - A `sourceLabel(source)` helper in `apps/web/src/lib/event-labels.ts` that maps `auto:logs` to "Detected from logs" and leaves other sources as today; use it in `components/incident-row.tsx`, `app/(app)/incidents/page.tsx` and `app/(app)/incidents/[id]/page.tsx`
    - _Requirements: 12.1_

  - [x] 5.2 Add the "Detect incidents from logs" card
    - Create `apps/web/src/components/detection-card.tsx` and mount it in `app/(app)/projects/[id]/page.tsx` after `ServicesCard`, for all members
    - Owners: shadcn `Select` for minimum level, `Input` for the numeric fields with client-side range checks, API field errors shown per field with `aria-invalid`, save with a `Button`; turning on uses `ConfirmButton` with copy that logs from the look-back period will be scanned and may open incidents and that no investigation starts automatically
    - Other members: the same values read-only
    - Status: values from the API only (last run, last success, scanned, opened, linked, limited, pending, last error, look-back state and period); states `LoadingBlock`, `ErrorBlock`, `EmptyBlock` "Detection has not run yet", and `OriginBadge` DEMO DATA for a Demo project; no simulated progress
    - Existing UI rules: B1 `Select`, B4 icon rule (`aria-hidden`, `data-icon="inline-start"`, `strokeWidth={1.75}`), tokens only, no browser-default controls, no em-dashes in copy
    - _Requirements: 11.1, 11.2, 11.3, 11.4, 11.5_

  - [x] 5.3 Add the detection evidence panel on the incident
    - Create `apps/web/src/components/detection-evidence.tsx` and mount it on the Summary tab in `components/incident-workspace.tsx` when `incident.source === "auto:logs"`
    - Lists detection records (outcome Opened, Linked or Not opened, window, count) and, per record, matching log records (time, level, service, message, record id), 50 per page with the total from `X-Total-Count`; loading, empty and error states; all text rendered as plain React children
    - Shows "Found in logs stored before detection was enabled" when a detection record has `fromLookBack`. The design reads this from the `incident.created` event payload, but no API endpoint returns incident-level events without an investigation, so the flag comes from `GET /incidents/{id}/detections`; the listed detection records also make links visible on the incident
    - The start-investigation action stays exactly as for other incidents; DEMO DATA label on non-Live incidents through the existing `OriginBadge`
    - _Requirements: 5.2, 7.9, 8.3, 9.2, 12.2, 12.4_

  - [x] 5.4 Confirm dashboard counts
    - Check that the dashboard queries in `app/(app)/page.tsx`, `components/home-widgets.tsx` and the API `/dashboard` handler count incidents regardless of `source`; change nothing if so, otherwise remove the source filter
    - _Requirements: 12.5, 8.3_

  - [x] 5.5 Write Playwright tests (written, not run)
    - Create `apps/web/e2e/detection.spec.ts` (demo profile): owner sees editable controls and the enable confirmation copy; a Member sees read-only values; the card shows its empty state before a run and DEMO DATA on the demo project; a seeded auto-detected demo incident shows "Detected from logs" on the list and detail, DEMO DATA, its detection records, matching log records with the total, and the look-back note
    - Add the project page with the card and an `auto:logs` incident detail page to `noBrowserDefaults` and the button-icon checks in `e2e/controls.spec.ts`, and to the light, dark and 390px screenshots in `e2e/lists-visual.spec.ts`
    - _Requirements: 11.1, 11.2, 11.3, 11.4, 11.5, 12.1, 12.2, 12.4, 8.3_

  - [x] 5.6 Run the quick checks and commit
    - In `apps/web`: `npx tsc --noEmit` and `npx eslint src e2e`; fix any failure before committing
    - Commit only the new and changed web files and e2e specs; do not stage `states.tsx`
    - _Requirements: 11.5_

- [x] 6. Documentation (one commit)
  - **Quick checks only (user preference)**: this task writes no code tests and runs no suites; task 7 runs everything.
  - _Requirements: 15.1, 15.2, 15.3, 14.4_

  - [x] 6.1 Write the detection rules doc
    - Create `docs/detection.md`: settings, defaults and ranges; grouping by exact service and Message_Pattern; fixed UTC windows and the boundary trade-off; severity mapping; cooldown and linking; look-back, resume and stop; per-cycle limits and the `NotOpenedLimit` outcome; the four worker env settings; that detection sends nothing off the host and starts no investigation
    - Link it from `docs/log-ingestion.md`; add a line to "What leaves the host" in `docs/security.md`
    - _Requirements: 15.1, 15.2, 14.4_

  - [x] 6.2 Add the README note and commit
    - `README.md`: list detection from stored logs as the third way incidents are created, next to manual entry and the alert webhook, linking `docs/detection.md`
    - Commit only the doc changes
    - _Requirements: 15.3_

- [ ] 7. Final verification checkpoint (runs everything once)
  - This is the first and only task that runs the full suites. Fix failures in the task that owns the code, as follow-up commits
  - Contracts and schema: `pwsh -File scripts/generate-contracts.ps1 -Check` and `pwsh -File scripts/export-schema.ps1 -Check`
  - API: `dotnet test services/api/HauntOps.sln`, including `DetectionTests`, the isolation tests and the redaction parity test
  - Worker: `uv run pytest` in `services/ai-worker`, including `test_detection.py` (parity, idempotency, concurrency, two-project isolation, no-egress)
  - Web: `npx tsc --noEmit`, `npx eslint src e2e` and `npm run build` in `apps/web`
  - Stack: `docker compose up -d --build`, then the full Playwright suite `npx playwright test` in `apps/web` against `http://127.0.0.1:3000`
  - Fresh install: `powershell -ExecutionPolicy Bypass -File scripts/e2e-fresh-install.ps1`; confirm detection is off for every project, including the demo project
  - Manual end to end: enable detection on a project with stored error records, wait one cycle, see one incident labelled "Detected from logs" with matching records, re-save settings and restart the worker, confirm no duplicate
  - Visual review: the light, dark and 390px screenshots of the project page card and the incident detection panel from `lists-visual.spec.ts`; nothing scrolls horizontally at 390px, no browser-default controls, DEMO DATA visible; fix any violation
  - Ensure all tests pass; ask the user if questions arise
  - _Requirements: 1.1, 4.4, 10.8, 11.5, 14.2, 14.3_

## Task Dependency Graph

The order is linear because each top-level task is one commit that builds on the previous one. Within a task, test sub-tasks depend on the implementation sub-tasks before them, and the last sub-task (quick checks and commit) depends on all others.

```json
{
  "waves": [
    { "id": 0, "tasks": ["1.1"] },
    { "id": 1, "tasks": ["1.2"] },
    { "id": 2, "tasks": ["1.3"] },
    { "id": 3, "tasks": ["2.1"] },
    { "id": 4, "tasks": ["2.2"] },
    { "id": 5, "tasks": ["2.3"] },
    { "id": 6, "tasks": ["2.4"] },
    { "id": 7, "tasks": ["3.1", "3.2", "3.3"] },
    { "id": 8, "tasks": ["3.4", "3.5", "3.6", "3.7", "3.8"] },
    { "id": 9, "tasks": ["3.9"] },
    { "id": 10, "tasks": ["4.1"] },
    { "id": 11, "tasks": ["4.2", "4.3"] },
    { "id": 12, "tasks": ["4.4"] },
    { "id": 13, "tasks": ["4.5", "4.6", "4.7", "4.8", "4.9", "4.10", "4.11", "4.12", "4.13", "4.14", "4.15", "4.16", "4.17", "4.18"] },
    { "id": 14, "tasks": ["4.19"] },
    { "id": 15, "tasks": ["5.1"] },
    { "id": 16, "tasks": ["5.2", "5.3", "5.4"] },
    { "id": 17, "tasks": ["5.5"] },
    { "id": 18, "tasks": ["5.6"] },
    { "id": 19, "tasks": ["6.1"] },
    { "id": 20, "tasks": ["6.2"] },
    { "id": 21, "tasks": ["7"] }
  ]
}
```

## Notes

- Sub-tasks marked `*` (4.11, 4.17) are optional property tests. The isolation (3.5, 3.7, 4.18), idempotency (4.7, 4.8) and normalisation parity (4.6) tests are required.
- Property tests are written in tasks 1 to 6 and first executed in task 7, per the user's preference.
- Design gaps resolved in these tasks: `detector_states` gets `look_back_due`, `look_back_until` and two total counters (2.1); stop-on-disable reads `detection_settings.enabled` (4.2); `db.append_event` accepts a null investigation id (4.2); the look-back note reads `fromLookBack` from the detections endpoint instead of the event payload (5.3).
