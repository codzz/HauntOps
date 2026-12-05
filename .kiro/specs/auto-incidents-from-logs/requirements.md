# Requirements Document

## Introduction

Today an incident is created in only two ways: a person enters it by hand, or a monitoring system sends a signed request to the alert webhook. Log records that a project already sends to HauntOps (structured JSON or OTLP/HTTP) are used only after someone opens an incident and starts an investigation.

This feature adds a per-project log detector. When a project owner turns it on, HauntOps opens incidents by itself when stored log records show a burst of errors: at least N records with the same service and message pattern inside one time window. When the detector is turned on, it also scans the logs already stored for a look-back period, so bursts that happened before the feature was enabled become incidents too.

The detector works only on data already stored in HauntOps. It calls no model and no external service, and it writes only facts taken from stored records. It does not start investigations; a person still decides when to investigate, as with webhook incidents.

### Out of scope

- Metrics, traces and CI/CD failures as incident sources (separate future specs).
- Adapters for Prometheus, Grafana Loki, Elastic or Azure Monitor.
- Anomaly detection with statistics beyond a fixed threshold, or with machine learning.
- Automatic investigation of detected incidents (tracked in issue #2).
- Matching detected bursts to manual or webhook incidents.

### Defaults the maintainer should confirm

These values are proposals. Each is marked "(confirm)" in the criteria below.

| Setting or rule | Proposed default | Allowed range |
|---|---|---|
| Enabled | Off, for every project including the demo project | On or off |
| Minimum level | error | warn, error, fatal |
| Threshold | 10 matching records | 2 to 10,000 |
| Window | 5 minutes, fixed windows aligned to UTC | 1 to 60 minutes |
| Look-back on enable | 24 hours | 0 to 168 hours (7 days) |
| Cooldown after resolution | 30 minutes | 0 to 1,440 minutes |
| Severity mapping | warn: Medium, error: High, fatal: Critical | Fixed rule |
| Cycle interval | 60 seconds | Installation setting |
| Work per project per cycle | 20,000 records, 30 seconds | Installation setting |
| New incidents per project per cycle | 10 | Installation setting |

Fixed windows make the idempotency key deterministic. The trade-off: a burst that straddles a window boundary (for example 6 records before 10:05 and 6 after) does not reach a threshold of 10 in either window. A sliding window would catch it but needs a more complex key. (confirm)

## Glossary

- **Log_Detector**: The background process that reads stored log records, finds bursts and opens or links Auto_Incidents.
- **Detection_Settings**: The per-project configuration of the Log_Detector: enabled, minimum level, threshold, window length, look-back period and cooldown.
- **Matching_Record**: A stored log record of the project whose level is at or above the minimum level in the Detection_Settings.
- **Message_Pattern**: A log message after normalisation, in which ids, numbers, hex values and quoted values are replaced by placeholders (for example `<n>`, `<str>`, `<uuid>`). The log investigator already uses this normalisation to group records.
- **Detection_Group**: The set of Matching_Records of one project with the same service name and the same Message_Pattern.
- **Window**: A fixed time interval of the configured length, aligned to UTC (for example 10:00:00 to 10:05:00), applied to the record's logged time.
- **Burst**: A Detection_Group and Window in which the count of Matching_Records is at least the threshold.
- **Detection_Record**: A stored row for one Burst, recording the group, the Window, the counts, the record ids and the Auto_Incident it opened or was linked to.
- **Auto_Incident**: An incident opened by the Log_Detector. Its source is `auto:logs`.
- **Look_Back_Scan**: A one-time scan of Matching_Records already stored, covering the look-back period before the moment the detector was enabled.
- **Cooldown**: The time after an Auto_Incident is resolved during which a new Burst of the same Detection_Group does not open a new incident.
- **Detector_Status**: The per-project record of what the Log_Detector did: last run time, records scanned, incidents opened, Bursts linked, last error and Look_Back_Scan progress.
- **Project_Owner**: A user with the Owner role in the project.
- **Project_Member**: A user with any role in the project.
- **Redaction**: The existing replacement of secret-like values with a `[REDACTED:kind]` marker before text is stored, shown or put into a prompt.
- **API**: The HauntOps ASP.NET Core API.
- **Web_App**: The HauntOps Next.js web application.

## Requirements

### Requirement 1: Detection settings

**User Story:** As a project owner, I want to turn log detection on or off and tune it for my project, so that HauntOps opens incidents for the error bursts I care about and no others.

#### Acceptance Criteria

1. THE API SHALL store one set of Detection_Settings per project, with enabled set to off by default for every new and existing project, including the demo project. (confirm)
2. THE API SHALL use these defaults for a project that has never changed its Detection_Settings: minimum level error, threshold 10, window 5 minutes, look-back 24 hours, cooldown 30 minutes. (confirm)
3. WHEN a Project_Owner submits Detection_Settings THE API SHALL accept them only if minimum level is one of warn, error or fatal, threshold is an integer from 2 to 10,000, window is an integer from 1 to 60 minutes, look-back is an integer from 0 to 168 hours and cooldown is an integer from 0 to 1,440 minutes.
4. IF submitted Detection_Settings are outside the allowed values or contain unknown fields THEN THE API SHALL reject the request with a 400 problem details response that names each failing field, and SHALL leave the stored settings unchanged.
5. IF a user who is a Project_Member but not a Project_Owner submits Detection_Settings THEN THE API SHALL reject the request with 403 and leave the stored settings unchanged.
6. IF a user who is not a Project_Member reads or submits Detection_Settings or Detector_Status for a project THEN THE API SHALL respond with 404, so the response does not reveal whether the project exists.
7. WHEN a Project_Member reads Detection_Settings THE API SHALL return the current settings and the Detector_Status of that project.
8. WHEN a Project_Owner turns enabled from on to off THE Log_Detector SHALL stop opening and linking incidents for that project within one cycle, and THE API SHALL leave existing Auto_Incidents unchanged.

### Requirement 2: Audit of settings changes

**User Story:** As a project owner, I want every change to the detection settings recorded, so that I can see who turned detection on or changed its thresholds and when.

#### Acceptance Criteria

1. WHEN a Project_Owner saves Detection_Settings that differ from the stored ones THE API SHALL write one audit entry in the same transaction, with the actor id, actor email, timestamp, project id, and the old and new value of every changed field.
2. WHEN a Project_Owner saves Detection_Settings identical to the stored ones THE API SHALL write no audit entry and SHALL leave the stored settings unchanged.
3. IF writing the audit entry fails THEN THE API SHALL not store the new Detection_Settings.

### Requirement 3: Matching and grouping

**User Story:** As an on-call engineer, I want records that describe the same failure grouped together even when ids and numbers differ, so that one failure produces one incident rather than one per request.

#### Acceptance Criteria

1. THE Log_Detector SHALL consider only Matching_Records, that is records of the project with a level at or above the configured minimum level, using the order trace, debug, info, warn, error, fatal.
2. THE Log_Detector SHALL compute the Message_Pattern with the same normalisation the log investigator uses, so that a message produces the same Message_Pattern in both, verified by a shared set of test cases (for example `timeout after 5000ms` and `timeout after 37ms` give one pattern).
3. THE Log_Detector SHALL place two Matching_Records in the same Detection_Group only if they belong to the same project, have exactly the same service name and have the same Message_Pattern.
4. THE Log_Detector SHALL assign each Matching_Record to the Window that contains its logged time, using fixed Windows of the configured length aligned to UTC. (confirm)
5. WHEN the count of Matching_Records of one Detection_Group in one Window reaches the threshold THE Log_Detector SHALL treat that Detection_Group and Window as a Burst.
6. WHEN Matching_Records for one Window arrive in more than one ingestion batch THE Log_Detector SHALL count them together, so that a Window that reaches the threshold only after a later batch still becomes a Burst.
7. WHILE the count of Matching_Records of a Detection_Group in a Window is below the threshold THE Log_Detector SHALL open no incident and link nothing for that Window.
8. THE Log_Detector SHALL never group records of different projects, including records with the same service name and message.

### Requirement 4: One incident per burst

**User Story:** As an on-call engineer, I want exactly one incident for a burst, even when detection reruns or runs twice at the same time, so that the incident list does not fill with duplicates.

#### Acceptance Criteria

1. WHEN the Log_Detector finds a Burst and no Auto_Incident of the same Detection_Group is open, investigating or within its Cooldown THEN THE Log_Detector SHALL open one Auto_Incident with status Open and store a Detection_Record that points to it.
2. THE Log_Detector SHALL give each Auto_Incident an idempotency key derived from the project id, service name, Message_Pattern and Window start, and THE API SHALL enforce uniqueness of the key within the project with a database constraint.
3. THE API SHALL enforce with a database constraint that at most one Detection_Record exists per project, Detection_Group and Window.
4. WHEN the Log_Detector processes the same stored records again (after a restart, a retry or a second Look_Back_Scan) THE Log_Detector SHALL open no additional incident and create no additional Detection_Record for a Burst that already has one.
5. WHEN two Log_Detector instances process the same Burst at the same time THE system SHALL end with exactly one Auto_Incident and one Detection_Record for that Burst, and SHALL report no error to the owner for the losing attempt.
6. WHEN the Log_Detector opens Auto_Incidents in one cycle for one project THE Log_Detector SHALL open at most 10 of them; IF more Bursts qualify THEN THE Log_Detector SHALL store a Detection_Record for each remaining Burst with the outcome "not opened: limit reached", open no incident for them, and show their count in the Detector_Status. (confirm)

### Requirement 5: Ongoing bursts and cooldown

**User Story:** As an on-call engineer, I want a failure that continues for an hour to stay one incident, and a failure that returns after I resolved it to open a new one, so that the incident list matches what actually happened.

#### Acceptance Criteria

1. WHEN the Log_Detector finds a Burst and an Auto_Incident of the same Detection_Group has status Open or Investigating THEN THE Log_Detector SHALL link the Burst to that incident by storing a Detection_Record that points to it, and SHALL open no new incident.
2. WHEN the Log_Detector links a Burst to an existing Auto_Incident THEN THE Log_Detector SHALL leave the incident's title, description, severity, status and start time unchanged and SHALL record the link as an incident event (Requirement 13), so that the change is visible on the incident timeline.
3. WHEN the Log_Detector finds a Burst whose Window starts before the resolution time of the latest Auto_Incident of the same Detection_Group plus the Cooldown THEN THE Log_Detector SHALL link the Burst to that resolved incident, SHALL leave its status Resolved, and SHALL open no new incident.
4. WHEN the Log_Detector finds a Burst whose Window starts at or after the resolution time of the latest Auto_Incident of the same Detection_Group plus the Cooldown THEN THE Log_Detector SHALL open a new Auto_Incident.
5. WHEN a person reopens a resolved Auto_Incident THEN THE Log_Detector SHALL treat it as open for linking from that point on.
6. THE Log_Detector SHALL match Bursts only against Auto_Incidents, and SHALL not link Bursts to manual or webhook incidents.

### Requirement 6: Look-back over stored logs

**User Story:** As a project owner who already sends logs to HauntOps, I want detection to look at the logs I stored before turning it on, so that failures that already happened appear as incidents too.

#### Acceptance Criteria

1. WHEN a Project_Owner turns enabled from off to on THE Log_Detector SHALL run one Look_Back_Scan over the project's Matching_Records whose logged time falls within the configured look-back period before the moment of enabling.
2. WHEN the configured look-back period is 0 hours THE Log_Detector SHALL skip the Look_Back_Scan and record it as "skipped: look-back is 0" in the Detector_Status.
3. THE Log_Detector SHALL apply the same grouping, threshold, linking, Cooldown and limit rules to the Look_Back_Scan as to new records (Requirements 3, 4 and 5).
4. WHEN the Look_Back_Scan opens an Auto_Incident THE Log_Detector SHALL set the incident start time to the logged time of the earliest Matching_Record of the Burst, not to the time of the scan.
5. WHEN the Look_Back_Scan opens an Auto_Incident THE Log_Detector SHALL state in the description that the Burst was found in logs stored before detection was enabled, with the scan time and the covered period.
6. THE Log_Detector SHALL split a Look_Back_Scan across cycles within the per-cycle bounds of Requirement 10 and SHALL resume where it stopped, without skipping or double-counting records.
7. WHEN a Project_Owner turns enabled off during a Look_Back_Scan THE Log_Detector SHALL stop the scan within one cycle and record it as "stopped" in the Detector_Status.
8. WHEN a Project_Owner turns enabled on again after it was off THE Log_Detector SHALL run a new Look_Back_Scan, and the uniqueness rules of Requirement 4 SHALL prevent duplicates of Bursts found by an earlier scan.

### Requirement 7: Incident content from stored records only

**User Story:** As an on-call engineer, I want a detected incident to tell me exactly what was seen and where, using only real records, so that I can trust it and find the source.

#### Acceptance Criteria

1. THE Log_Detector SHALL build every field of an Auto_Incident only from stored log records, the Detection_Settings and the registered services of the project, and SHALL call no model and no external service.
2. THE Log_Detector SHALL set the title to the service name and the redacted Message_Pattern, truncated to 300 characters.
3. THE Log_Detector SHALL write a description that contains: the record count in the Burst, the highest level seen, the service name, the redacted Message_Pattern, the first and last logged time, the Window, the threshold and window length that applied, and the ids and redacted excerpts (at most 300 characters each) of up to 5 sample records.
4. THE Log_Detector SHALL state in the description that the incident was created automatically from stored log records, that no model was used and that it has not been investigated.
5. THE Log_Detector SHALL set severity from the highest level among the Burst's Matching_Records with this fixed rule: warn gives Medium, error gives High, fatal gives Critical, and THE documentation SHALL describe this rule. (confirm)
6. THE Log_Detector SHALL set source to `auto:logs`.
7. WHEN the Burst's service name equals the name of a service registered in the project THE Log_Detector SHALL link the incident to that service; WHEN it does not THE Log_Detector SHALL link no service and SHALL write the name into the description as a service not registered in the project, and SHALL not register it.
8. THE Log_Detector SHALL apply Redaction to the title, description, excerpts and event payloads before storing them, and SHALL keep the description within the incident description limit of 20,000 characters.
9. THE system SHALL treat the text of an Auto_Incident as untrusted data: THE Web_App SHALL render it as plain text, and a later investigation SHALL place it inside untrusted-content delimiters like any other incident text.

### Requirement 8: Demo and live origin

**User Story:** As a user evaluating HauntOps with the demo project, I want incidents detected from demo logs labelled as demo data, so that I never mistake them for live evidence.

#### Acceptance Criteria

1. WHEN the project's origin is Demo, or any Matching_Record of the Burst has an origin other than Live, THE Log_Detector SHALL set the Auto_Incident's origin to Demo.
2. WHEN the project's origin is Live and every Matching_Record of the Burst has origin Live THE Log_Detector SHALL set the Auto_Incident's origin to Live.
3. WHEN the Web_App shows an Auto_Incident with an origin other than Live THE Web_App SHALL show the DEMO DATA label on the incident list row, the incident detail page and the dashboard.
4. THE Log_Detector SHALL give events and Detection_Records the same origin as the Auto_Incident they belong to.

### Requirement 9: Investigation stays a human decision

**User Story:** As a project owner, I want detected incidents to wait for a person before they are investigated, so that no incident details go to a model provider and no tests run without someone deciding.

#### Acceptance Criteria

1. WHEN the Log_Detector opens or links an Auto_Incident THE Log_Detector SHALL create no investigation and no investigation job.
2. WHEN a Project_Member opens an Auto_Incident that has no investigation THE Web_App SHALL show the same start-investigation action as for manual and webhook incidents.
3. WHEN an investigation of an Auto_Incident runs THE system SHALL run it exactly as for any other incident, with no detector-specific stage.

### Requirement 10: Background detection with bounded work and visible status

**User Story:** As a project owner, I want detection to run steadily in the background and to show me what it did and whether it failed, so that I know it is working.

#### Acceptance Criteria

1. WHILE a project's Detection_Settings are enabled THE Log_Detector SHALL run a detection cycle for that project at the configured cycle interval, 60 seconds by default. (confirm)
2. THE Log_Detector SHALL read at most 20,000 records and spend at most 30 seconds per project per cycle, and SHALL continue with the remaining records in the next cycle without skipping any. (confirm)
3. WHEN more than one Log_Detector instance runs THE system SHALL let only one instance process a given project at a time.
4. THE Log_Detector SHALL process records after they are stored, regardless of whether they arrived as structured JSON or OTLP/HTTP.
5. IF a detection cycle fails THEN THE Log_Detector SHALL store the redacted error message (at most 1,000 characters) and its time in the Detector_Status, SHALL not mark the unprocessed records as processed, and SHALL retry in a later cycle with bounded backoff.
6. THE Log_Detector SHALL update the Detector_Status after every cycle with: last run time, last successful run time, records scanned in the last cycle and in total, incidents opened in the last cycle and in total, Bursts linked, Bursts not opened because of the limit, whether records were still pending, and the last error.
7. THE Log_Detector SHALL record the Look_Back_Scan state in the Detector_Status as one of not started, skipped, running, completed, stopped or failed, with the covered period, the records scanned and the incidents opened.
8. THE Log_Detector SHALL not change the schema; THE API SHALL own all new tables and constraints through EF Core migrations.

### Requirement 11: Settings card in the project page

**User Story:** As a project owner, I want to configure detection and see its status on the project page, so that I do not need the API or the database to know what it is doing.

#### Acceptance Criteria

1. THE Web_App SHALL show a "Detect incidents from logs" card on the project page with the current Detection_Settings and the Detector_Status.
2. WHEN the viewer is a Project_Owner THE Web_App SHALL let them change each setting, validate the allowed ranges before sending, and show the API's field errors when it rejects the change.
3. WHEN the viewer is a Project_Member but not a Project_Owner THE Web_App SHALL show the settings and status read-only.
4. WHEN a Project_Owner turns detection on THE Web_App SHALL state before saving that logs from the look-back period will be scanned and may open incidents, and that no investigation starts automatically.
5. THE Web_App SHALL show loading, error, empty ("Detection has not run yet") and DEMO DATA states for the card, and SHALL show only values returned by the API, with no simulated progress.

### Requirement 12: Detected incidents in lists, detail and dashboard

**User Story:** As an on-call engineer, I want to see which incidents were detected from logs and jump to the records behind them, so that I can check the evidence myself.

#### Acceptance Criteria

1. WHEN the Web_App shows an incident with source `auto:logs` on the incident list or the incident detail page THE Web_App SHALL show the source as "Detected from logs".
2. WHEN a Project_Member opens an Auto_Incident THE Web_App SHALL show its Detection_Records and, for each, the matching log records (time, level, service, redacted message, record id), at most 50 per Detection_Record with the total count.
3. THE API SHALL serve the matching log records of an Auto_Incident only to Project_Members of the incident's project, and SHALL return 404 to anyone else.
4. WHEN the Look_Back_Scan opened an Auto_Incident THE Web_App SHALL show on the incident detail page that it was found in logs stored before detection was enabled.
5. THE Web_App SHALL include Auto_Incidents in the dashboard counts and lists (open, investigating, critical and high severity, recently resolved) in the same way as other incidents.

### Requirement 13: Events

**User Story:** As an on-call engineer, I want the incident timeline to show when and why an incident was created or extended by detection, so that the history is complete.

#### Acceptance Criteria

1. WHEN the Log_Detector opens an Auto_Incident THE Log_Detector SHALL persist an `incident.created` event in the same transaction, with the source `auto:logs`, the Detection_Record id, the record count, the Window and whether it came from the Look_Back_Scan.
2. WHEN the Log_Detector links a Burst to an existing Auto_Incident THE Log_Detector SHALL persist an `incident.detection_linked` event in the same transaction, with the Detection_Record id, the record count and the Window.
3. THE system SHALL persist each event before it is broadcast over SignalR, through the existing transactional outbox, so that clients that reconnect recover it from the event history.
4. THE event payloads SHALL contain no log message text other than the redacted Message_Pattern.

### Requirement 14: Security, privacy and data egress

**User Story:** As a project owner, I want detection to stay inside my project and my host, so that turning it on does not expose data to other projects or to the outside.

#### Acceptance Criteria

1. THE API and the Log_Detector SHALL filter every query of log records, Detection_Settings, Detector_Status, Detection_Records and Auto_Incidents by project, and every API endpoint SHALL check that the caller is a member of that project.
2. THE test suite SHALL include a cross-project isolation test for each new endpoint, proving that a member of one project gets 404 for another project's Detection_Settings, Detector_Status and matching log records.
3. THE test suite SHALL include a test proving that identical records ingested into two projects produce one Auto_Incident in each project and none shared between them.
4. THE Log_Detector SHALL make no outbound network call and SHALL send no data to a model provider, so that enabling detection sends nothing off the host in any model mode.
5. THE Log_Detector SHALL store no secrets in incidents, events, Detection_Records or the Detector_Status, applying the existing Redaction to all text taken from log records.
6. THE API SHALL limit the size of a Detection_Settings request to 4 KB.

### Requirement 15: Documentation

**User Story:** As a self-hosting operator, I want the detection rules written down, so that I can predict when an incident will be opened.

#### Acceptance Criteria

1. THE documentation SHALL describe the Detection_Settings, their defaults and ranges, the grouping and Window rule, the severity mapping, the Cooldown, the Look_Back_Scan and the per-cycle limits.
2. THE documentation SHALL state that detection sends no data off the host and does not start investigations.
3. THE README SHALL list detection from stored logs as a third way incidents are created, next to manual entry and the alert webhook.
