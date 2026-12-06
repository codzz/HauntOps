# Detecting incidents from logs

HauntOps can open an incident when the log records already stored in a project show a burst: many records at or above a chosen level, from one service, with the same message pattern, in one time window. This is the third way incidents are created, next to manual entry and the [alert webhook](ingestion.md#alert-webhook).

Detection is off for every project, including the demo project, until an owner turns it on. It reads only log records stored in HauntOps (see [log-ingestion.md](log-ingestion.md) and [ingestion.md](ingestion.md)). It calls no model, starts no investigation and sends nothing off the host.

## Settings

Set per project on the project page, in the card "Detect incidents from logs". Every member sees the settings and the status. Only owners can change them.

| Setting | API field | Default | Range | Meaning |
|---|---|---|---|---|
| Detection | `enabled` | off | on or off | Whether the detector runs for this project |
| Minimum level | `minimumLevel` | `error` | `warn`, `error`, `fatal` | Records at this level or higher count |
| Records per burst | `threshold` | 10 | 2 to 10,000 records | Matching records needed in one window |
| Window | `windowMinutes` | 5 | 1 to 60 minutes | Length of the fixed UTC window |
| Look-back when turned on | `lookBackHours` | 24 | 0 to 168 hours | How far back stored logs are scanned when detection is turned on |
| Cooldown after resolution | `cooldownMinutes` | 30 | 0 to 1,440 minutes | How long after a resolution a new burst is linked to the resolved incident instead of opening a new one |

A project whose settings were never saved uses the defaults. Changes apply from the next cycle to the records read after it; records already read are not scanned again. Only turning detection on starts a look-back scan.

Turning detection off opens and links no further incidents. Incidents it already opened stay as they are.

### API

| Request | Who | Notes |
|---|---|---|
| `GET /api/v1/projects/{id}/detection/settings` | Any member | Settings and status. Defaults and a "has not run yet" status when nothing is stored |
| `GET /api/v1/projects/{id}/detection/status` | Any member | Status only |
| `PUT /api/v1/projects/{id}/detection/settings` | Owners | All six fields are required |
| `GET /api/v1/incidents/{id}/detections` | Any member | Detection records of an incident, newest window first, at most 200, total in `X-Total-Count` |
| `GET /api/v1/incidents/{id}/detections/logs?detectionRecordId=` | Any member | The log records of one detection record, 50 per page (`skip`, `take` up to 50), total in `X-Total-Count`. Messages are redacted on every read |

- **Access:** a caller who is not a member of the project gets 404, the same answer as for a project that does not exist. A member who is not an owner gets 403 on `PUT`, and nothing is stored.
- **Validation:** unknown fields and out-of-range values are each named in a 400 response, and nothing is stored. Bodies over 4 KB get 413. `PUT` is rate limited with the other actions (60 per minute per user, `RateLimit__ActionsPerMinute`).
- **Audit:** a save that changes something writes one `detection.settings_updated` audit entry with the actor and the old and new value of each changed field, in the same transaction as the settings. A save with identical values writes nothing.

## Rules

### Matching records

A record matches when its level is at or above the minimum level, in the order trace, debug, info, warn, error, fatal. The window a record belongs to is taken from the record's own timestamp, not from when it arrived.

### Grouping

Records are grouped by project, exact service name and message pattern. Records of different projects are never counted together.

The message pattern is the one the log investigator uses (`fingerprint` in `services/ai-worker/hauntops_worker/agents/log_investigator.py`, shared by both). The full raw message is redacted first. Then UUIDs, quoted values, hex strings of 8 or more characters and numbers are replaced with placeholders, whitespace is collapsed, and the result is cut to 300 characters. So `timeout after 5000ms` and `timeout after 37ms` are one pattern.

### Windows and the threshold

Windows are fixed UTC intervals of the set length, counted from the Unix epoch. With 5-minute windows they are 10:00 to 10:05, 10:05 to 10:10, and so on. A record at exactly 10:05 belongs to the second window.

A burst is a group whose matching records in one window reach the threshold. When a new record touches a window, the detector recounts that whole window over every stored matching record of the service. Records that arrived in different batches or cycles are therefore counted together, and a window reaches the threshold as soon as enough of its records are stored.

Two trade-offs follow from fixed windows:

- **Boundaries:** a burst that straddles a window boundary can stay below the threshold in both windows. With a threshold of 10 and 5-minute windows, 6 records at 10:03 and 6 at 10:06 open nothing. A shorter window or a lower threshold reduces this.
- **First write is final:** a burst is written once, as a detection record, when its window first reaches the threshold. Records of the same group that arrive later in that window are stored as usual but are not added to the detection record, its count or its incident. The next window is checked on its own.

### Opening or linking

For each burst the detector looks at the newest incident it opened for the same group (same service and pattern). Manual and webhook incidents are never matched, even when their text is the same.

| Newest detected incident of the group | Result | Detection record outcome |
|---|---|---|
| None | A new incident is opened | `Opened` |
| Open or Investigating (a reopened incident counts as open) | The burst is linked to it | `LinkedOpen` |
| Resolved, and the burst's window starts before resolution time plus the cooldown | The burst is linked to it; the incident stays resolved | `LinkedResolved` |
| Resolved, and the window starts at or after resolution time plus the cooldown | A new incident is opened | `Opened` |

Linking never changes the incident's title, description, severity, status or start time. It adds an `incident.detection_linked` event. Opening adds an `incident.created` event. Both payloads carry only the detection record id, the record count, the window, the outcome or look-back flag, and the redacted message pattern (see [contracts.md](contracts.md)). Events are stored first and then broadcast to open browsers.

Each burst is written in one transaction. The detection record is unique per project, service, pattern and window start, and the incident carries an idempotency key derived from the same values. A second cycle, a worker restart or a second worker therefore cannot open a second incident for the same burst.

### The incident

- **Title:** `<service>: <message pattern>`, at most 300 characters.
- **Description:** a statement that the incident was created automatically from stored log records, that no model was used and that it has not been investigated; the service, pattern, record count, highest level, first and last record time, window and rule; and up to 5 sample records with their ids and redacted excerpts of at most 300 characters. At most 20,000 characters.
- **Severity:** from the highest level among the burst's records.

  | Highest level | Severity |
  |---|---|
  | warn | Medium |
  | error | High |
  | fatal | Critical |

- **Start time:** the earliest record of the burst.
- **Service:** linked when the service name exactly matches the name of a service registered in the project, or a previous name of a renamed service (a current name wins). Otherwise the description says that the service is not registered, and no service is added.
- **Source:** `auto:logs`, shown in the web app as "Detected from logs".
- **Origin:** Live only when the project is Live and every record of the burst is Live. Otherwise Demo, shown as DEMO DATA. The detection record and the event get the same origin. A linked burst takes the origin of the incident it is linked to.

### Look-back scan

Turning detection on (off to on) starts a look-back scan over logs stored before that moment. It reads matching records whose timestamp is in `[enable time - look-back hours, enable time)` and that were stored before the enable time. Windows at the edges of that period are counted whole, so records just outside the period can count towards a burst found by the scan.

Incidents opened by the scan start at their earliest record, not at the scan time. Their description adds "Found in logs stored before detection was enabled", the scan time and the covered period. The incident's detection evidence shows "Found in historical logs".

| State | Meaning |
|---|---|
| Not started | Detection was turned on; the scan runs with the next cycle |
| Skipped | The look-back is 0 hours, so nothing stored earlier is scanned |
| Running | The scan is in progress. It resumes from its own cursor in the next cycle |
| Completed | The whole period was scanned |
| Stopped | Detection was turned off during the scan. The detector checks this at the start of a cycle and before each window and burst, so it stops within one cycle |
| Failed | A cycle failed during the scan. The next cycle resumes from the stored cursor |

While the scan runs, the live scan waits. After it, the detector reads records stored at or after the enable time, in the order they were stored. Records stored while detection was off are covered only by the look-back of the next enabling, and only inside its period.

### Cycles and limits

The worker runs one bounded cycle per due project, after investigation jobs and repository discovery. Each cycle:

- reads at most `HAUNTOPS_DETECTION_MAX_RECORDS` records and stops after `HAUNTOPS_DETECTION_CYCLE_BUDGET_SECONDS`. Remaining records are read by later cycles, and the status shows "Records pending". A cursor never moves past a record whose window was not fully processed;
- opens at most `HAUNTOPS_DETECTION_MAX_NEW_INCIDENTS` incidents per project. Each further burst that would open an incident is stored as a detection record with the outcome `NotOpenedLimit` and no incident, and counted under "Bursts not opened (limit reached)". Such a burst is not opened later, because its detection record exists. Linking is not limited;
- schedules the project's next cycle `HAUNTOPS_DETECTION_CYCLE_SECONDS` later.

A failed cycle keeps its cursors, stores the error (redacted, at most 1,000 characters) on the status, and retries with exponential backoff from 10 seconds up to 5 minutes. Bursts already written stay and are skipped on retry. Each project is claimed with a lease (`FOR UPDATE SKIP LOCKED`), so several workers can run without processing a project twice at the same time.

### Worker settings

Installation-wide caps, read by the worker from the environment (`.env.example`):

| Variable | Default | Range |
|---|---|---|
| `HAUNTOPS_DETECTION_CYCLE_SECONDS` | 60 | 1 to 3,600 seconds between cycles of one project |
| `HAUNTOPS_DETECTION_MAX_RECORDS` | 20000 | 1 to 1,000,000 records read per cycle and project |
| `HAUNTOPS_DETECTION_CYCLE_BUDGET_SECONDS` | 30 | above 0, at most 55 seconds per cycle, so the worker health check stays green |
| `HAUNTOPS_DETECTION_MAX_NEW_INCIDENTS` | 10 | 1 to 1,000 incidents opened per cycle and project |

## In the web app

- **Project page:** the card "Detect incidents from logs". Owners edit the settings; turning detection on asks for confirmation and says that stored logs from the look-back period will be scanned, that incidents may be opened and that no investigation starts automatically (or, when auto-investigate is on for the project, that each one also starts an investigation). Other members see the values read-only. The status shows last run, last success, next run, records scanned, incidents opened, bursts linked, bursts not opened, records pending, the last error and the look-back state and period, all as stored by the worker. Before the first cycle it shows "Detection has not run yet".
- **Incident list and detail:** the source reads "Detected from logs".
- **Detection evidence:** on the Summary tab of a detected incident, each detection record with its outcome, window, count and pattern, and the matching log records (time, level, service, redacted message, record id), 50 at a time with the total. Starting an investigation works as for any other incident.

## Data and privacy

- **Nothing leaves the host.** The detector talks only to PostgreSQL. It makes no outbound network call and sends nothing to a model provider, in replay and in live model mode.
- **No investigation is started.** The detector creates no investigation and no job. Investigating stays a human decision, unless a project owner has turned on auto-investigate for the project: then the incident is picked up like any other new incident (see [Auto-investigate](ingestion.md#auto-investigate)).
- **Redaction:** text taken from log records (pattern, title, description excerpts, stored errors) is redacted before it is stored. Log records themselves stay as received; the matching-records endpoint redacts each message when it is read.
- **Project scoping:** every query of the detector and of the endpoints above is filtered by project, and the endpoints check membership.
