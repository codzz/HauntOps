"""
Log detection: open or link `auto:logs` incidents from log records already stored in HauntOps.

The first half holds the pure helpers of the detector: level matching, UTC window alignment, the message pattern,
the idempotency key, the open/link/cooldown decision and the incident and event content. None of them performs
I/O, calls a model or makes a network call. The pattern is the log investigator's `fingerprint` itself (redact the
full raw message, then normalise, then cut to 300), so both agree on how a message is normalised (see
testdata/detection-vectors.json). Text is always redacted whole before it is cut, and never redacted after a cut.

The second half claims a project's detector_states row with FOR UPDATE SKIP LOCKED (like investigation jobs and
discovery records) and runs one bounded cycle over the project's stored log records. It talks only to PostgreSQL:
no HTTP client, no model, no outbound call. It never creates an investigation or a job.

Cycle rules:
- Two scans share one per-cycle budget of records and wall-clock time. The look-back scan (while `look_back_due`)
  reads records stored before enabling (`ingested_at < look_back_until`) whose `logged_at` is in
  `[look_back_until - hours, look_back_until)`, ordered by `(logged_at, id)` with its own resume cursor. The live
  scan reads records ingested at or after `look_back_until`, ordered by `(ingested_at, id)` after the live cursor.
- A slice only says which (window, service) units were touched. Each unit is recounted in SQL over every stored
  Matching_Record of that service in the whole window, so batches, slices and both scans count together. A window
  at the edge of the look-back period is therefore counted whole.
- Units run in (window start, service) order and patterns inside a unit in pattern order. A cursor advances only
  over the leading slice records whose unit was fully processed, so a stop for time, a disable or a failure never
  skips a record. The unit of the first slice record always runs, so every cycle makes progress.
- Each burst is one transaction. A unique violation means another attempt already wrote it: rolled back, no error.
"""

from __future__ import annotations

import hashlib
import logging
import time
import uuid
from collections.abc import Mapping, Sequence
from dataclasses import dataclass, field
from datetime import UTC, datetime, timedelta
from typing import Annotated, Any, Final, Literal

import psycopg
from psycopg import errors as pg_errors
from pydantic import AwareDatetime, BaseModel, ConfigDict, Field, ValidationError

from hauntops_worker.agents.log_investigator import fingerprint
from hauntops_worker.contracts.generated.detection_created_event_schema import (
    DetectionCreatedEventPayload,
)
from hauntops_worker.contracts.generated.detection_created_event_schema import (
    DetectionWindow as CreatedWindow,
)
from hauntops_worker.contracts.generated.detection_linked_event_schema import (
    DetectionLinkedEventPayload,
    Outcome,
)
from hauntops_worker.contracts.generated.detection_linked_event_schema import (
    DetectionWindow as LinkedWindow,
)
from hauntops_worker.db import Origin, append_event
from hauntops_worker.jobs import backoff_seconds
from hauntops_worker.safety import redact, truncate

log = logging.getLogger("hauntops.detection")

SOURCE: Final = "auto:logs"
PATTERN_LIMIT = 300
TITLE_LIMIT = 300
EXCERPT_LIMIT = 300
DESCRIPTION_LIMIT = 20_000
MAX_SAMPLES = 5

# Stored as the API's LogSeverity enum names (Trace ... Fatal); compared case-insensitively.
LEVELS: tuple[str, ...] = ("trace", "debug", "info", "warn", "error", "fatal")
_RANK: dict[str, int] = {name: rank for rank, name in enumerate(LEVELS)}
_SEVERITY: dict[str, Severity] = {"warn": "Medium", "error": "High", "fatal": "Critical"}

_EPOCH = datetime(1970, 1, 1, tzinfo=UTC)
_MICROSECOND = timedelta(microseconds=1)

type Severity = Literal["Low", "Medium", "High", "Critical"]
type IncidentStatus = Literal["Open", "Investigating", "Resolved"]
type LookBackState = Literal["NotStarted", "Skipped", "Running", "Completed", "Stopped", "Failed"]
type MinimumLevel = Literal["Warn", "Error", "Fatal"]
type DetectionOutcome = Literal["Opened", "LinkedOpen", "LinkedResolved", "NotOpenedLimit"]


class _Model(BaseModel):
    model_config = ConfigDict(frozen=True, extra="forbid")


# ---------------------------------------------------------------------------------------------------------------------
# Models: claimed work, settings, bursts, decisions, drafts and the cycle result.
# ---------------------------------------------------------------------------------------------------------------------


class DetectionSettings(_Model):
    """A snapshot of one project's detection_settings row (defaults match an absent row)."""

    enabled: bool = False
    minimum_level: MinimumLevel = "Error"
    threshold: Annotated[int, Field(ge=2, le=10_000)] = 10
    window_minutes: Annotated[int, Field(ge=1, le=60)] = 5
    look_back_hours: Annotated[int, Field(ge=0, le=168)] = 24
    cooldown_minutes: Annotated[int, Field(ge=0, le=1440)] = 30

    @property
    def cooldown(self) -> timedelta:
        return timedelta(minutes=self.cooldown_minutes)


class ClaimedDetection(_Model):
    """One project's detector_states row after it was claimed, with its settings snapshot and cursors."""

    project_id: uuid.UUID
    project_origin: Origin
    settings: DetectionSettings
    live_cursor_ingested_at: AwareDatetime | None = None
    live_cursor_id: uuid.UUID | None = None
    look_back_state: LookBackState = "NotStarted"
    look_back_due: bool = False
    look_back_until: AwareDatetime | None = None
    look_back_from: AwareDatetime | None = None
    look_back_cursor_logged_at: AwareDatetime | None = None
    look_back_cursor_id: uuid.UUID | None = None
    # Scheduling as claimed; together they give the previous failure's backoff (the table has no failure count).
    next_run_at: AwareDatetime | None = None
    last_error_at: AwareDatetime | None = None


class DetectionLimits(_Model):
    """Installation knobs for one cycle. Defaults are the requirement values; task 4.3 reads them from env."""

    cycle_seconds: Annotated[int, Field(ge=1)] = 60
    max_records: Annotated[int, Field(ge=1)] = 20_000
    budget_seconds: Annotated[float, Field(gt=0)] = 30.0
    max_new_incidents: Annotated[int, Field(ge=0)] = 10
    lease_seconds: Annotated[int, Field(ge=5)] = 60
    backoff_base_seconds: Annotated[int, Field(ge=0)] = 10
    backoff_max_seconds: Annotated[int, Field(ge=0)] = 300


class BurstRecord(_Model):
    """A stored Matching_Record of a burst. `message` is the raw stored text; it is redacted only when used."""

    id: uuid.UUID
    logged_at: AwareDatetime
    level: str
    message: str
    origin: Origin


class BurstSample(_Model):
    id: uuid.UUID
    logged_at: AwareDatetime
    level: str
    message: str


class Burst(_Model):
    """A (Detection_Group, Window) whose Matching_Record count reached the threshold."""

    service: Annotated[str, Field(max_length=200)]
    pattern: Annotated[str, Field(max_length=PATTERN_LIMIT)]
    window_start: AwareDatetime
    window_end: AwareDatetime
    window_minutes: Annotated[int, Field(ge=1, le=60)]
    record_count: Annotated[int, Field(ge=1)]
    highest_level: str
    first_logged_at: AwareDatetime
    last_logged_at: AwareDatetime
    all_live: bool
    record_ids: list[uuid.UUID]
    samples: Annotated[list[BurstSample], Field(max_length=MAX_SAMPLES)]

    @classmethod
    def from_records(cls, service: str, window_start_at: datetime, window_minutes: int,
                     records: Sequence[BurstRecord]) -> Burst:
        """Aggregate the records of one group and window. The pattern is computed from the first record."""
        if not records:
            raise ValueError("A burst needs at least one record.")
        ordered = sorted(records, key=lambda r: (r.logged_at, str(r.id)))
        start = window_start(window_start_at, window_minutes)
        return cls(
            service=service,
            pattern=pattern(ordered[0].message),
            window_start=start,
            window_end=start + timedelta(minutes=window_minutes),
            window_minutes=window_minutes,
            record_count=len(ordered),
            highest_level=max((r.level for r in ordered), key=level_rank),
            first_logged_at=ordered[0].logged_at,
            last_logged_at=ordered[-1].logged_at,
            all_live=all(r.origin == "Live" for r in ordered),
            record_ids=[r.id for r in ordered],
            samples=[BurstSample(id=r.id, logged_at=r.logged_at, level=r.level, message=r.message)
                     for r in ordered[:MAX_SAMPLES]],
        )


class LatestAutoIncident(_Model):
    """The newest `auto:logs` incident of a Detection_Group. Manual and webhook incidents are never passed here."""

    id: uuid.UUID
    status: IncidentStatus
    resolved_at: AwareDatetime | None = None


class Open(_Model):
    outcome: Literal["Opened"] = "Opened"


class LinkOpen(_Model):
    outcome: Literal["LinkedOpen"] = "LinkedOpen"
    incident_id: uuid.UUID


class LinkResolved(_Model):
    outcome: Literal["LinkedResolved"] = "LinkedResolved"
    incident_id: uuid.UUID


type Decision = Open | LinkOpen | LinkResolved


class LookBackPeriod(_Model):
    start: AwareDatetime
    end: AwareDatetime


class IncidentDraft(_Model):
    """Every column of a new Auto_Incident, built only from stored records, settings and registered services."""

    title: Annotated[str, Field(max_length=TITLE_LIMIT)]
    description: Annotated[str, Field(max_length=DESCRIPTION_LIMIT)]
    severity: Severity
    status: Literal["Open"] = "Open"
    source: Literal["auto:logs"] = SOURCE
    origin: Origin
    occurred_at: AwareDatetime
    service_id: uuid.UUID | None
    idempotency_key: Annotated[str, Field(max_length=200)]


class CycleResult(_Model):
    """What one detection cycle did, written to detector_states."""

    status: Literal["completed", "failed", "lease_lost", "stopped"]
    records_scanned: Annotated[int, Field(ge=0)] = 0
    incidents_opened: Annotated[int, Field(ge=0)] = 0
    bursts_linked: Annotated[int, Field(ge=0)] = 0
    bursts_limited: Annotated[int, Field(ge=0)] = 0
    pending: bool = False
    look_back_state: LookBackState = "NotStarted"
    look_back_scanned: Annotated[int, Field(ge=0)] = 0
    look_back_opened: Annotated[int, Field(ge=0)] = 0
    error: Annotated[str | None, Field(max_length=1000)] = None


# ---------------------------------------------------------------------------------------------------------------------
# Matching, windows, pattern and key.
# ---------------------------------------------------------------------------------------------------------------------


def level_rank(level: str) -> int:
    """Rank in the order trace < debug < info < warn < error < fatal. Raises ValueError for an unknown level."""
    rank = _RANK.get(level.strip().lower())
    if rank is None:
        raise ValueError(f"Unknown log level: {level!r}")
    return rank


def is_matching(level: str, minimum: str) -> bool:
    """True when a record's level is at or above the minimum level. A record with an unknown level never matches."""
    floor = level_rank(minimum)
    try:
        return level_rank(level) >= floor
    except ValueError:
        return False


def window_start(logged_at: datetime, minutes: int) -> datetime:
    """The start of the fixed UTC window containing `logged_at`: the largest multiple of `minutes` from the epoch."""
    if logged_at.tzinfo is None or logged_at.utcoffset() is None:
        raise ValueError("logged_at must be timezone-aware.")
    if minutes < 1:
        raise ValueError("Window length must be at least one minute.")
    elapsed = (logged_at - _EPOCH) // _MICROSECOND
    size = minutes * 60 * 1_000_000
    return _EPOCH + timedelta(microseconds=elapsed - elapsed % size)


def pattern(message: str) -> str:
    """
    The Message_Pattern: the log investigator's fingerprint, which redacts the full raw message before it normalises
    and cuts it to 300 characters. The result is already redacted and is never redacted again.
    """
    return truncate(fingerprint(message), PATTERN_LIMIT)


def idempotency_key(project_id: uuid.UUID, service: str, message_pattern: str, window_start_at: datetime) -> str:
    """`auto:logs:<sha256(project|service|pattern|window_start_iso)>`, deterministic per project, group and window."""
    if window_start_at.tzinfo is None or window_start_at.utcoffset() is None:
        raise ValueError("window_start must be timezone-aware.")
    material = "|".join((str(project_id), service, message_pattern, window_start_at.astimezone(UTC).isoformat()))
    return f"{SOURCE}:{hashlib.sha256(material.encode('utf-8')).hexdigest()}"


# ---------------------------------------------------------------------------------------------------------------------
# Decision.
# ---------------------------------------------------------------------------------------------------------------------


def decide(window_start_at: datetime, latest_auto_incident: LatestAutoIncident | None, cooldown: timedelta) -> Decision:
    """
    Open a new Auto_Incident or link the burst to the group's latest one.

    Open or Investigating (a reopened incident is Open again) -> LinkOpen. Resolved and the window starts before
    resolved_at + cooldown -> LinkResolved (the incident stays resolved). Otherwise, or with no Auto_Incident -> Open.
    A resolved incident with no recorded resolution time cannot be shown to be within its cooldown, so it opens.
    """
    if latest_auto_incident is None:
        return Open()
    if latest_auto_incident.status in ("Open", "Investigating"):
        return LinkOpen(incident_id=latest_auto_incident.id)
    resolved_at = latest_auto_incident.resolved_at
    if resolved_at is not None and window_start_at < resolved_at + cooldown:
        return LinkResolved(incident_id=latest_auto_incident.id)
    return Open()


# ---------------------------------------------------------------------------------------------------------------------
# Incident and event content.
# ---------------------------------------------------------------------------------------------------------------------


def severity_for(highest_level: str) -> Severity:
    """Fixed rule: warn -> Medium, error -> High, fatal -> Critical."""
    severity = _SEVERITY.get(highest_level.strip().lower())
    if severity is None:
        raise ValueError(f"No severity rule for level {highest_level!r}; the minimum level is warn, error or fatal.")
    return severity


def incident_origin(project_origin: Origin, all_records_live: bool) -> Origin:
    """Live only when the project is Live and every record of the burst is Live; otherwise Demo."""
    return "Live" if project_origin == "Live" and all_records_live else "Demo"


def _ts(dt: datetime) -> str:
    return dt.astimezone(UTC).isoformat(timespec="seconds")


def _records(n: int) -> str:
    return f"{n} record" if n == 1 else f"{n} records"


def build_incident(burst: Burst, settings: DetectionSettings, registered_services: Mapping[str, uuid.UUID],
                   scan_time: datetime, is_look_back: bool, *, project_id: uuid.UUID, project_origin: Origin,
                   look_back_period: LookBackPeriod | None = None) -> IncidentDraft:
    """
    Build the Auto_Incident for a burst. Every value comes from the burst's stored records, the settings and the
    project's registered services (exact name match).

    Each untrusted piece is redacted whole and then cut to its limit; the pieces are joined without redacting again.
    Redacting text after it was cut could expand a cut `[REDACTED:...]` marker back past the limit, or match a
    value the cut created, so there is no redaction of the assembled title or description.
    """
    if is_look_back and look_back_period is None:
        raise ValueError("A look-back incident needs the covered period.")
    service_id = registered_services.get(burst.service)
    service = redact(burst.service)
    title = truncate(f"{service}: {burst.pattern}", TITLE_LIMIT)

    lines = [
        "Created automatically from stored log records. No model was used, and this incident has not been investigated.",
    ]
    if is_look_back and look_back_period is not None:
        lines.append(
            f"Found in logs stored before detection was enabled, by the look-back scan at {_ts(scan_time)} "
            f"covering {_ts(look_back_period.start)} to {_ts(look_back_period.end)}."
        )
    lines += [
        "",
        f"Service: {service}",
    ]
    if service_id is None:
        lines.append(f"The service \"{service}\" is not registered in the project, so no service is linked.")
    lines += [
        f"Message pattern: {burst.pattern}",
        f"Records: {burst.record_count}",
        f"Highest level: {burst.highest_level.lower()}",
        f"First record: {_ts(burst.first_logged_at)}",
        f"Last record: {_ts(burst.last_logged_at)}",
        f"Window: {_ts(burst.window_start)} to {_ts(burst.window_end)} (UTC)",
        (f"Rule: at least {_records(settings.threshold)} at level {settings.minimum_level.lower()} or above "
         f"in a {burst.window_minutes}-minute window."),
        "",
        f"Sample records ({len(burst.samples)} of {burst.record_count}):",
    ]
    for sample in burst.samples[:MAX_SAMPLES]:
        excerpt = truncate(redact(sample.message), EXCERPT_LIMIT)  # the full raw message is redacted, then cut
        lines.append(f"- {sample.id} {_ts(sample.logged_at)} {sample.level.upper()}: {excerpt}")

    # Every untrusted piece above is already redacted (the pattern by `fingerprint`), so the join is not redacted again.
    description = truncate("\n".join(lines), DESCRIPTION_LIMIT)
    return IncidentDraft(
        title=title,
        description=description,
        severity=severity_for(burst.highest_level),
        origin=incident_origin(project_origin, burst.all_live),
        occurred_at=burst.first_logged_at,
        service_id=service_id,
        idempotency_key=idempotency_key(project_id, burst.service, burst.pattern, burst.window_start),
    )


def created_event_payload(detection_record_id: uuid.UUID, burst: Burst, is_look_back: bool) -> DetectionCreatedEventPayload:
    """Payload of the detector's `incident.created` event. Carries no message text other than the redacted pattern."""
    return DetectionCreatedEventPayload(
        source=SOURCE,
        detectionRecordId=detection_record_id,
        recordCount=burst.record_count,
        window=CreatedWindow(start=burst.window_start, end=burst.window_end, minutes=burst.window_minutes),
        lookBack=is_look_back,
        messagePattern=burst.pattern,  # already redacted and at most 300 characters; not redacted again
    )


def linked_event_payload(detection_record_id: uuid.UUID, burst: Burst,
                         decision: LinkOpen | LinkResolved) -> DetectionLinkedEventPayload:
    """Payload of `incident.detection_linked`. Carries no message text other than the redacted pattern."""
    return DetectionLinkedEventPayload(
        detectionRecordId=detection_record_id,
        recordCount=burst.record_count,
        window=LinkedWindow(start=burst.window_start, end=burst.window_end, minutes=burst.window_minutes),
        outcome=Outcome(decision.outcome),
        messagePattern=burst.pattern,  # already redacted and at most 300 characters; not redacted again
    )


# ---------------------------------------------------------------------------------------------------------------------
# Claim: one project's detector_states row, leased with FOR UPDATE SKIP LOCKED.
# ---------------------------------------------------------------------------------------------------------------------

# Canonical LogSeverity names as the API stores them (EF stores enums by name).
_LEVEL_NAMES: tuple[str, ...] = ("Trace", "Debug", "Info", "Warn", "Error", "Fatal")
_ERROR_LIMIT = 1000

type BurstOutcome = Literal["Opened", "LinkedOpen", "LinkedResolved", "NotOpenedLimit", "AlreadyDone"]


def claim_next_detection(conn: psycopg.Connection[Any], worker_id: str, lease_seconds: int) -> ClaimedDetection | None:
    """
    Claim one enabled project whose detector is due and not leased (or whose lease expired).

    In the same transaction: create the detector_states row of an enabled project that has none, exactly as the API
    does on enabling (look-back due, until the settings' last change); and mark the look-back of a disabled project
    whose row is not leased as Stopped. A leased row is left to its running cycle, which sees the disable itself.
    """
    with conn.transaction(), conn.cursor() as cur:
        cur.execute(
            """
            INSERT INTO detector_states (project_id, next_run_at, look_back_state, look_back_due, look_back_until,
                records_scanned_last, records_scanned_total, incidents_opened_last, incidents_opened_total,
                bursts_linked_last, bursts_linked_total, bursts_limited_last, bursts_limited_total, pending,
                look_back_scanned, look_back_opened)
            SELECT d.project_id, now(), 'NotStarted', true, LEAST(d.updated_at, now()), 0, 0, 0, 0, 0, 0, 0, 0, false, 0, 0
            FROM detection_settings d
            WHERE d.enabled AND NOT EXISTS (SELECT 1 FROM detector_states s WHERE s.project_id = d.project_id)
            ON CONFLICT (project_id) DO NOTHING
            """
        )
        cur.execute(
            """
            UPDATE detector_states s
            SET look_back_state = 'Stopped', look_back_due = false
            FROM detection_settings d
            WHERE d.project_id = s.project_id AND NOT d.enabled AND s.look_back_due
              AND (s.lease_expires_at IS NULL OR s.lease_expires_at < now())
            """
        )
        cur.execute(
            """
            WITH next AS (
                SELECT s.project_id FROM detector_states s
                JOIN detection_settings d ON d.project_id = s.project_id
                WHERE d.enabled AND s.next_run_at <= now()
                  AND (s.lease_expires_at IS NULL OR s.lease_expires_at < now())
                ORDER BY s.next_run_at, s.project_id
                FOR UPDATE OF s SKIP LOCKED
                LIMIT 1
            )
            UPDATE detector_states s
            SET locked_by = %(worker)s, lease_expires_at = now() + make_interval(secs => %(lease)s)
            FROM next
            WHERE s.project_id = next.project_id
            RETURNING s.project_id, s.live_cursor_ingested_at, s.live_cursor_id, s.look_back_state, s.look_back_due,
                      s.look_back_until, s.look_back_from, s.look_back_cursor_logged_at, s.look_back_cursor_id,
                      s.next_run_at, s.last_error_at
            """,
            {"worker": worker_id, "lease": lease_seconds},
        )
        state = cur.fetchone()
        if state is None:
            return None
        cur.execute(
            """
            SELECT d.enabled, d.minimum_level, d.threshold, d.window_minutes, d.look_back_hours, d.cooldown_minutes,
                   p.origin
            FROM detection_settings d JOIN projects p ON p.id = d.project_id
            WHERE d.project_id = %s
            """,
            (state["project_id"],),
        )
        row = cur.fetchone()
    if row is None:
        return None  # project deleted; the cascade removes the state row
    try:
        return ClaimedDetection(
            project_id=state["project_id"],
            project_origin=row["origin"],
            settings=DetectionSettings(
                enabled=row["enabled"], minimum_level=row["minimum_level"], threshold=row["threshold"],
                window_minutes=row["window_minutes"], look_back_hours=row["look_back_hours"],
                cooldown_minutes=row["cooldown_minutes"]),
            live_cursor_ingested_at=state["live_cursor_ingested_at"], live_cursor_id=state["live_cursor_id"],
            look_back_state=state["look_back_state"], look_back_due=state["look_back_due"],
            look_back_until=state["look_back_until"], look_back_from=state["look_back_from"],
            look_back_cursor_logged_at=state["look_back_cursor_logged_at"],
            look_back_cursor_id=state["look_back_cursor_id"],
            next_run_at=state["next_run_at"], last_error_at=state["last_error_at"],
        )
    except ValidationError as ex:
        # Stored values the API would never accept: record it and back off instead of crashing the worker loop.
        log.error("Detector state of project %s is invalid.", state["project_id"])
        defaults = DetectionLimits()
        _release_failed(conn, state["project_id"], worker_id, f"Invalid detection settings or state: {ex}",
                        _retry_delay(state["next_run_at"], state["last_error_at"], defaults.backoff_base_seconds,
                                     defaults.backoff_max_seconds), _Tally())
        return None


# ---------------------------------------------------------------------------------------------------------------------
# Cycle.
# ---------------------------------------------------------------------------------------------------------------------


type _Unit = tuple[datetime, str]  # (window start, service)
type _Halt = Literal["disabled", "lease_lost"] | None


@dataclass(frozen=True)
class _SliceRow:
    id: uuid.UUID
    cursor_at: datetime
    unit: _Unit


@dataclass
class _Tally:
    opened: int = 0
    linked: int = 0
    limited: int = 0
    look_back_opened: int = 0


@dataclass
class _Cycle:
    conn: psycopg.Connection[Any]
    claimed: ClaimedDetection
    worker_id: str
    limits: DetectionLimits
    deadline: float
    scan_time: datetime
    levels: list[str]
    services: dict[str, uuid.UUID]
    look_back_period: LookBackPeriod | None = None
    tally: _Tally = field(default_factory=_Tally)
    done: set[_Unit] = field(default_factory=set)


def matching_levels(minimum: str) -> list[str]:
    """Lower-case level names at or above `minimum`, for the SQL level filter."""
    floor = level_rank(minimum)
    return [name for name in LEVELS if _RANK[name] >= floor]


def run_cycle(conn: psycopg.Connection[Any], claimed: ClaimedDetection, worker_id: str,
              limits: DetectionLimits | None = None) -> CycleResult:
    """
    Run one bounded detection cycle for a claimed project, write the status and release the lease.

    On success the cursors advance over the processed records and `next_run_at = now + cycle_seconds`. On failure
    the cursors stay, the redacted error (at most 1,000 characters) is stored and `next_run_at` backs off; bursts
    already committed stay, and a later cycle skips them because their detection record exists.
    """
    limits = limits or DetectionLimits()
    settings = claimed.settings
    cycle = _Cycle(conn=conn, claimed=claimed, worker_id=worker_id, limits=limits,
                   deadline=time.monotonic() + limits.budget_seconds, scan_time=datetime.now(UTC),
                   levels=matching_levels(settings.minimum_level), services={})
    lb_state: LookBackState = claimed.look_back_state
    lb_due = claimed.look_back_due
    lb_until = claimed.look_back_until
    lb_from = claimed.look_back_from
    lb_cursor = (claimed.look_back_cursor_logged_at, claimed.look_back_cursor_id)
    live_cursor = (claimed.live_cursor_ingested_at, claimed.live_cursor_id)
    scanned = lb_scanned = 0
    pending = False
    try:
        halt = _check(cycle)
        if halt is None:
            cycle.services = _registered_services(cycle)
        records_left = limits.max_records

        if halt is None and lb_due:
            if lb_until is None:
                lb_until = cycle.scan_time  # the API always sets it on enabling; never scan without an end
            if settings.look_back_hours == 0:
                lb_state, lb_due = "Skipped", False  # shown as "skipped: look-back is 0"
            else:
                if lb_state not in ("Running", "Failed") or lb_from is None:
                    lb_from = lb_until - timedelta(hours=settings.look_back_hours)
                    lb_cursor = (None, None)
                lb_state = "Running"
                cycle.look_back_period = LookBackPeriod(start=lb_from, end=lb_until)
                rows, more = _read_look_back(cycle, lb_from, lb_until, lb_cursor, records_left)
                done, halt = _process_slice(cycle, rows, from_look_back=True)
                if done:
                    lb_cursor = (rows[done - 1].cursor_at, rows[done - 1].id)
                scanned += done
                lb_scanned += done
                records_left -= len(rows)
                if done == len(rows) and not more and halt is None:
                    lb_state, lb_due = "Completed", False
                else:
                    pending = True

        if halt is None:
            budget_left = records_left if time.monotonic() < cycle.deadline and not pending else 0
            rows, more = _read_live(cycle, lb_until, live_cursor, budget_left)
            done, halt = _process_slice(cycle, rows, from_look_back=False)
            if done:
                live_cursor = (rows[done - 1].cursor_at, rows[done - 1].id)
            scanned += done
            pending = pending or more or done < len(rows)

        if halt == "lease_lost":
            return _result("lease_lost", cycle.tally, scanned, pending, lb_state, lb_scanned)
        if halt == "disabled" and lb_due:
            lb_state, lb_due = "Stopped", False
    except Exception as ex:  # every failure is recorded on the status and retried with backoff
        log.exception("Detection cycle for project %s failed.", claimed.project_id)
        conn.rollback()
        raw_error = f"{type(ex).__name__}: {ex}"
        message = _error_text(raw_error)
        delay = _retry_delay(claimed.next_run_at, claimed.last_error_at,
                             limits.backoff_base_seconds, limits.backoff_max_seconds)
        # A due look-back keeps its stored cursor and resumes from it next cycle ("Failed" resumes like "Running").
        failed_state: LookBackState = ("Failed" if claimed.look_back_due and settings.look_back_hours > 0
                                       else claimed.look_back_state)
        released = _release_failed(conn, claimed.project_id, worker_id, raw_error, delay, cycle.tally,
                                   look_back_state=failed_state)
        return _result("failed" if released else "lease_lost", cycle.tally, 0, True, failed_state, 0, message)

    with conn.transaction(), conn.cursor() as cur:
        t = cycle.tally
        cur.execute(
            """
            UPDATE detector_states
            SET live_cursor_ingested_at = %(live_at)s, live_cursor_id = %(live_id)s,
                look_back_state = %(lb_state)s, look_back_due = %(lb_due)s, look_back_until = %(lb_until)s,
                look_back_from = %(lb_from)s, look_back_cursor_logged_at = %(lb_at)s, look_back_cursor_id = %(lb_id)s,
                last_run_at = now(), last_success_at = now(),
                records_scanned_last = %(scanned)s, records_scanned_total = records_scanned_total + %(scanned)s,
                incidents_opened_last = %(opened)s, incidents_opened_total = incidents_opened_total + %(opened)s,
                bursts_linked_last = %(linked)s, bursts_linked_total = bursts_linked_total + %(linked)s,
                bursts_limited_last = %(limited)s, bursts_limited_total = bursts_limited_total + %(limited)s,
                pending = %(pending)s, last_error = NULL, last_error_at = NULL,
                look_back_scanned = look_back_scanned + %(lb_scanned)s,
                look_back_opened = look_back_opened + %(lb_opened)s,
                next_run_at = now() + make_interval(secs => %(next)s), locked_by = NULL, lease_expires_at = NULL
            WHERE project_id = %(project)s AND locked_by = %(worker)s
            """,
            {"live_at": live_cursor[0], "live_id": live_cursor[1], "lb_state": lb_state, "lb_due": lb_due,
             "lb_until": lb_until, "lb_from": lb_from, "lb_at": lb_cursor[0], "lb_id": lb_cursor[1],
             "scanned": scanned, "opened": t.opened, "linked": t.linked, "limited": t.limited, "pending": pending,
             "lb_scanned": lb_scanned, "lb_opened": t.look_back_opened, "next": limits.cycle_seconds,
             "project": claimed.project_id, "worker": worker_id},
        )
        if cur.rowcount != 1:
            return _result("lease_lost", cycle.tally, scanned, pending, lb_state, lb_scanned)
    return _result("stopped" if halt == "disabled" else "completed", cycle.tally, scanned, pending, lb_state,
                   lb_scanned)


def _result(status: Literal["completed", "failed", "lease_lost", "stopped"], tally: _Tally, scanned: int,
            pending: bool, look_back_state: LookBackState, look_back_scanned: int,
            error: str | None = None) -> CycleResult:
    return CycleResult(status=status, records_scanned=scanned, incidents_opened=tally.opened,
                       bursts_linked=tally.linked, bursts_limited=tally.limited, pending=pending,
                       look_back_state=look_back_state, look_back_scanned=look_back_scanned,
                       look_back_opened=tally.look_back_opened, error=error)


def _retry_delay(next_run_at: datetime | None, last_error_at: datetime | None, base: int, maximum: int) -> int:
    """
    Bounded exponential backoff via jobs.backoff_seconds. detector_states has no failure count, so the number of
    consecutive failures is recovered from the previous delay (next_run_at - last_error_at, both set by one statement;
    a success clears last_error_at).
    """
    attempts = 1
    if next_run_at is not None and last_error_at is not None:
        previous = (next_run_at - last_error_at).total_seconds()
        n = 1
        while n < 32 and backoff_seconds(n, base, maximum) < previous - 0.5:
            n += 1
        attempts = n + 1
    return backoff_seconds(attempts, base, maximum)


def _error_text(raw: str) -> str:
    """The stored error: the full raw text redacted, then cut to 1,000 characters (never redacted after the cut)."""
    return truncate(redact(raw), _ERROR_LIMIT)


def _release_failed(conn: psycopg.Connection[Any], project_id: uuid.UUID, worker_id: str, message: str, delay: int,
                    tally: _Tally, *, look_back_state: LookBackState | None = None) -> bool:
    """
    Store the failure, keep every cursor, count bursts already committed, back off and release the lease.
    `message` is the raw error text; it is redacted and bounded here, once.
    """
    with conn.transaction(), conn.cursor() as cur:
        cur.execute(
            """
            UPDATE detector_states
            SET last_run_at = now(), last_error = %(error)s, last_error_at = now(),
                look_back_state = COALESCE(%(lb_state)s::varchar, look_back_state),
                records_scanned_last = 0, pending = true,
                incidents_opened_last = %(opened)s, incidents_opened_total = incidents_opened_total + %(opened)s,
                bursts_linked_last = %(linked)s, bursts_linked_total = bursts_linked_total + %(linked)s,
                bursts_limited_last = %(limited)s, bursts_limited_total = bursts_limited_total + %(limited)s,
                look_back_opened = look_back_opened + %(lb_opened)s,
                next_run_at = now() + make_interval(secs => %(delay)s), locked_by = NULL, lease_expires_at = NULL
            WHERE project_id = %(project)s AND locked_by = %(worker)s
            """,
            {"error": _error_text(message), "lb_state": look_back_state, "opened": tally.opened,
             "linked": tally.linked, "limited": tally.limited, "lb_opened": tally.look_back_opened, "delay": delay,
             "project": project_id, "worker": worker_id},
        )
        return cur.rowcount == 1


def _check(cycle: _Cycle) -> _Halt:
    """Renew the lease and re-read `enabled`. Called at the start of the cycle, before each unit and each burst."""
    with cycle.conn.transaction(), cycle.conn.cursor() as cur:
        cur.execute(
            """
            UPDATE detector_states s SET lease_expires_at = now() + make_interval(secs => %s)
            FROM detection_settings d
            WHERE s.project_id = %s AND s.locked_by = %s AND d.project_id = s.project_id
            RETURNING d.enabled
            """,
            (cycle.limits.lease_seconds, cycle.claimed.project_id, cycle.worker_id),
        )
        row = cur.fetchone()
    if row is None:
        return "lease_lost"
    return None if row["enabled"] else "disabled"


def _registered_services(cycle: _Cycle) -> dict[str, uuid.UUID]:
    with cycle.conn.transaction(), cycle.conn.cursor() as cur:
        cur.execute("SELECT id, name, previous_names FROM project_services WHERE project_id = %s ORDER BY name, id",
                    (cycle.claimed.project_id,))
        rows = cur.fetchall()
        services: dict[str, uuid.UUID] = {}
        for row in rows:
            services.setdefault(row["name"], row["id"])  # exact name; the first of duplicate names wins
        # A renamed service still answers to its old names, unless another service now has that name.
        for row in rows:
            for old in row["previous_names"] or ():
                services.setdefault(old, row["id"])
        return services


def _slice_rows(cycle: _Cycle, rows: list[dict[str, Any]], cursor_column: str) -> list[_SliceRow]:
    minutes = cycle.claimed.settings.window_minutes
    return [_SliceRow(id=r["id"], cursor_at=r[cursor_column], unit=(window_start(r["logged_at"], minutes), r["service"]))
            for r in rows]


def _read_look_back(cycle: _Cycle, start: datetime, until: datetime,
                    cursor: tuple[datetime | None, uuid.UUID | None], limit: int) -> tuple[list[_SliceRow], bool]:
    """Matching_Records stored before enabling with logged_at in [start, until), after the look-back cursor."""
    with cycle.conn.transaction(), cycle.conn.cursor() as cur:
        cur.execute(
            """
            SELECT id, logged_at, service FROM log_records
            WHERE project_id = %(project)s AND lower(level) = ANY(%(levels)s) AND NOT pulled
              AND logged_at >= %(start)s AND logged_at < %(until)s AND ingested_at < %(until)s
              AND (%(at)s::timestamptz IS NULL OR (logged_at, id) > (%(at)s::timestamptz, %(id)s::uuid))
            ORDER BY logged_at, id
            LIMIT %(limit)s
            """,
            {"project": cycle.claimed.project_id, "levels": cycle.levels, "start": start, "until": until,
             "at": cursor[0], "id": cursor[1], "limit": limit + 1},
        )
        rows = cur.fetchall()
    return _slice_rows(cycle, rows[:limit], "logged_at"), len(rows) > limit


def _read_live(cycle: _Cycle, until: datetime | None, cursor: tuple[datetime | None, uuid.UUID | None],
               limit: int) -> tuple[list[_SliceRow], bool]:
    """
    Matching_Records ingested at or after `until` (the moment of enabling), after the live cursor. A cursor left
    from an earlier enabling is older than `until`, so the `until` bound wins and records ingested while detection
    was off are left to the look-back rule.
    """
    with cycle.conn.transaction(), cycle.conn.cursor() as cur:
        cur.execute(
            """
            SELECT id, logged_at, ingested_at, service FROM log_records
            WHERE project_id = %(project)s AND lower(level) = ANY(%(levels)s) AND NOT pulled
              AND (%(until)s::timestamptz IS NULL OR ingested_at >= %(until)s::timestamptz)
              AND (%(at)s::timestamptz IS NULL OR (ingested_at, id) > (%(at)s::timestamptz, %(id)s::uuid))
            ORDER BY ingested_at, id
            LIMIT %(limit)s
            """,
            {"project": cycle.claimed.project_id, "levels": cycle.levels, "until": until,
             "at": cursor[0], "id": cursor[1], "limit": limit + 1},
        )
        rows = cur.fetchall()
    return _slice_rows(cycle, rows[:limit], "ingested_at"), len(rows) > limit


def _process_slice(cycle: _Cycle, rows: list[_SliceRow], *, from_look_back: bool) -> tuple[int, _Halt]:
    """
    Process every unit the slice touched, in (window start, service) order, until done, out of time or halted.
    Returns how many leading slice records are fully processed (the cursor may advance over them) and the halt.
    """
    if not rows:
        return 0, None
    first = rows[0].unit
    halt: _Halt = None
    for unit in sorted({r.unit for r in rows}):
        if unit in cycle.done:
            continue
        if first in cycle.done and time.monotonic() >= cycle.deadline:
            break  # out of time; the unit of the first record has run, so the cursor still moves forward
        halt = _process_unit(cycle, unit, from_look_back=from_look_back)
        if halt is not None:
            break
        cycle.done.add(unit)
    done = 0
    for r in rows:
        if r.unit not in cycle.done:
            break
        done += 1
    return done, halt


def _process_unit(cycle: _Cycle, unit: _Unit, *, from_look_back: bool) -> _Halt:
    """Recount one (window, service) over all stored Matching_Records and handle each pattern at the threshold."""
    start, service = unit
    settings = cycle.claimed.settings
    end = start + timedelta(minutes=settings.window_minutes)
    if (halt := _check(cycle)) is not None:
        return halt
    project_id = cycle.claimed.project_id
    with cycle.conn.transaction(), cycle.conn.cursor() as cur:
        cur.execute(
            """
            SELECT message, count(*) AS n FROM log_records
            WHERE project_id = %s AND service = %s AND lower(level) = ANY(%s) AND logged_at >= %s AND logged_at < %s AND NOT pulled
            GROUP BY message
            """,
            (project_id, service, cycle.levels, start, end),
        )
        counts = cur.fetchall()
    totals: dict[str, int] = {}
    messages: dict[str, list[str]] = {}
    for row in counts:
        p = pattern(row["message"])
        totals[p] = totals.get(p, 0) + int(row["n"])
        messages.setdefault(p, []).append(row["message"])

    for p in sorted(totals):
        if totals[p] < settings.threshold:
            continue
        if (halt := _check(cycle)) is not None:
            return halt
        with cycle.conn.transaction(), cycle.conn.cursor() as cur:
            cur.execute(
                """
                SELECT 1 FROM detection_records
                WHERE project_id = %s AND service = %s AND message_pattern = %s AND window_start = %s
                """,
                (project_id, service, p, start),
            )
            if cur.fetchone() is not None:
                continue  # already handled by an earlier cycle, scan or instance
            cur.execute(
                """
                SELECT id, logged_at, level, message, origin FROM log_records
                WHERE project_id = %s AND service = %s AND lower(level) = ANY(%s) AND logged_at >= %s AND logged_at < %s AND NOT pulled
                  AND message = ANY(%s)
                ORDER BY logged_at, id
                """,
                (project_id, service, cycle.levels, start, end, messages[p]),
            )
            records = [BurstRecord(id=r["id"], logged_at=r["logged_at"], level=r["level"], message=r["message"],
                                   origin=r["origin"]) for r in cur.fetchall()]
        if len(records) < settings.threshold:
            continue  # records were deleted between the two reads
        burst = Burst.from_records(service, start, settings.window_minutes, records)
        outcome = write_burst(
            cycle.conn, cycle.claimed, burst, from_look_back=from_look_back,
            may_open=cycle.tally.opened < cycle.limits.max_new_incidents, registered_services=cycle.services,
            scan_time=cycle.scan_time, look_back_period=cycle.look_back_period if from_look_back else None)
        if outcome == "Opened":
            cycle.tally.opened += 1
            if from_look_back:
                cycle.tally.look_back_opened += 1
        elif outcome in ("LinkedOpen", "LinkedResolved"):
            cycle.tally.linked += 1
        elif outcome == "NotOpenedLimit":
            cycle.tally.limited += 1
    return None


# ---------------------------------------------------------------------------------------------------------------------
# One burst, one transaction.
# ---------------------------------------------------------------------------------------------------------------------


def write_burst(conn: psycopg.Connection[Any], claimed: ClaimedDetection, burst: Burst, *, from_look_back: bool,
                may_open: bool, registered_services: Mapping[str, uuid.UUID], scan_time: datetime,
                look_back_period: LookBackPeriod | None = None) -> BurstOutcome:
    """
    Write one burst in one transaction: the incident (when opening), its detection record and log links, and the
    `incident.created` or `incident.detection_linked` event with its outbox row. Linking never updates the incident.

    Returns "AlreadyDone" when a detection record for the (project, service, pattern, window) exists, or when a
    concurrent attempt wins a unique constraint; that attempt is rolled back and is not an error. This does not
    check the lease, so callers (and concurrency tests) rely on the constraints alone for idempotency.
    """
    project_id = claimed.project_id
    try:
        with conn.transaction(), conn.cursor() as cur:
            cur.execute(
                """
                SELECT 1 FROM detection_records
                WHERE project_id = %s AND service = %s AND message_pattern = %s AND window_start = %s
                """,
                (project_id, burst.service, burst.pattern, burst.window_start),
            )
            if cur.fetchone() is not None:
                return "AlreadyDone"

            latest, latest_origin = _latest_auto_incident(cur, project_id, burst.service, burst.pattern)
            decision = decide(burst.window_start, latest, claimed.settings.cooldown)
            incident_id: uuid.UUID | None
            outcome: DetectionOutcome
            if isinstance(decision, Open):
                if may_open:
                    draft = build_incident(burst, claimed.settings, registered_services, scan_time, from_look_back,
                                           project_id=project_id, project_origin=claimed.project_origin,
                                           look_back_period=look_back_period)
                    incident_id = uuid.uuid4()
                    cur.execute(
                        """
                        INSERT INTO incidents (id, project_id, service_id, title, description, severity, status, source,
                                               origin, occurred_at, created_at, idempotency_key)
                        VALUES (%s, %s, %s, %s, %s, %s, %s, %s, %s, %s, now(), %s)
                        """,
                        (incident_id, project_id, draft.service_id, draft.title, draft.description, draft.severity,
                         draft.status, draft.source, draft.origin, draft.occurred_at, draft.idempotency_key),
                    )
                    outcome, origin = "Opened", draft.origin
                else:
                    incident_id = None
                    outcome, origin = "NotOpenedLimit", incident_origin(claimed.project_origin, burst.all_live)
            else:
                incident_id = decision.incident_id
                outcome = decision.outcome
                origin = latest_origin or incident_origin(claimed.project_origin, burst.all_live)

            record_id = uuid.uuid4()
            cur.execute(
                """
                INSERT INTO detection_records (id, project_id, incident_id, service, message_pattern, window_start,
                    window_end, window_minutes, threshold, record_count, highest_level, first_logged_at, last_logged_at,
                    outcome, from_look_back, origin, created_at)
                VALUES (%s, %s, %s, %s, %s, %s, %s, %s, %s, %s, %s, %s, %s, %s, %s, %s, now())
                """,
                (record_id, project_id, incident_id, burst.service, burst.pattern, burst.window_start,
                 burst.window_end, burst.window_minutes, claimed.settings.threshold, burst.record_count,
                 _LEVEL_NAMES[level_rank(burst.highest_level)], burst.first_logged_at, burst.last_logged_at,
                 outcome, from_look_back, origin),
            )
            cur.execute(
                """
                INSERT INTO detection_record_logs (detection_record_id, log_record_id)
                SELECT %s, l.id FROM log_records l WHERE l.project_id = %s AND l.id = ANY(%s)
                """,
                (record_id, project_id, burst.record_ids),
            )
            if incident_id is not None and isinstance(decision, Open):
                append_event(cur, project_id=project_id, incident_id=incident_id, event_type="incident.created",
                             payload=created_event_payload(record_id, burst, from_look_back).model_dump(mode="json"),
                             origin=origin)
            elif isinstance(decision, LinkOpen | LinkResolved):
                append_event(cur, project_id=project_id, incident_id=decision.incident_id,
                             event_type="incident.detection_linked",
                             payload=linked_event_payload(record_id, burst, decision).model_dump(mode="json"),
                             origin=origin)
            return outcome
    except pg_errors.UniqueViolation:
        return "AlreadyDone"  # another attempt wrote this burst first; the transaction was rolled back


def _latest_auto_incident(cur: psycopg.Cursor[Any], project_id: uuid.UUID, service: str,
                          message_pattern: str) -> tuple[LatestAutoIncident | None, Origin | None]:
    """The newest `auto:logs` incident a detection record of this group points to. Never a manual or webhook one."""
    cur.execute(
        """
        SELECT i.id, i.status, i.resolved_at, i.origin FROM incidents i
        WHERE i.project_id = %(project)s AND i.source = %(source)s
          AND i.id IN (SELECT r.incident_id FROM detection_records r
                       WHERE r.project_id = %(project)s AND r.service = %(service)s
                         AND r.message_pattern = %(pattern)s AND r.incident_id IS NOT NULL)
        ORDER BY i.created_at DESC, i.id DESC
        LIMIT 1
        """,
        {"project": project_id, "source": SOURCE, "service": service, "pattern": message_pattern},
    )
    row = cur.fetchone()
    if row is None:
        return None, None
    return LatestAutoIncident(id=row["id"], status=row["status"], resolved_at=row["resolved_at"]), row["origin"]
