"""
Property 15: look-back scans the right records and dates incidents to the evidence (task 4.15).

A seeded random.Random builds record sets around a look-back period `[enable - h, enable)` that starts and ends
between window boundaries, so windows straddle both ends:
- inside: Matching_Records stored before enabling and logged in the period, including the last millisecond before
  enabling and a record logged exactly at the look-back start; below-level records next to them are never read;
- edge: a burst whose window straddles the look-back start. Its records logged before the start are not read but are
  counted with the window, so the burst is found although fewer than threshold of its records are in the period;
- outside: a burst in the window before the start, and a burst stored before enabling but logged at or after the
  moment of enabling; neither is read, so neither becomes a burst;
- late: records logged in the period but stored at or after enabling (one exactly at it). They are live records, not
  look-back records.

Each set is stored in a fresh project, detection is enabled with that moment as `look_back_until`, and the detector
runs until idle with a random per-cycle record cap. An independent count gives the expected detection records, the
look-back record count and the incidents. Opened incidents must start at the earliest record of their burst and
carry the look-back statement with the scan time and the covered period. A look-back of 0 hours records "Skipped"
and reads no stored record; disabling during a scan records "Stopped" within one cycle. All data is test data in
throwaway projects.

**Validates: Requirements 6.1, 6.2, 6.4, 6.5, 6.7**
"""

from __future__ import annotations

import random
import re
import uuid
from collections import defaultdict
from dataclasses import dataclass
from datetime import UTC, datetime, timedelta
from typing import Any, NamedTuple

import psycopg

from hauntops_worker.detection import (
    claim_next_detection,
    pattern,
    run_cycle,
    window_start,
)
from tests.conftest import (
    DETECTOR_WORKER,
    detection_limits,
    detection_rows,
    detector_state,
    incident_events_for,
    incidents_for,
    insert_logs,
    make_detection_due,
    run_detection_cycle,
    run_detection_until_idle,
    seed_detection,
    seed_project,
)

SEED = 15
ROUNDS = 4
MAIN = ("orders", "payments")
FUTURE = "future-svc"  # stored before enabling, logged at or after the moment of enabling
LATE = "late-svc"  # logged in the look-back period, stored at or after enabling: live records
TEMPLATES = {
    "orders": "Payment gateway timeout after {n} ms",
    "payments": "Connection refused: db-primary:{n}",
    FUTURE: "Inventory reservation failed for order {n}",
    LATE: "NullReferenceException in OrderService.Place (attempt {n})",
}
MATCHING = ("Error", "Fatal")  # every scenario uses minimum level Error
BELOW_MINIMUM = ("Debug", "Info", "Warn")
CAPS = (1, 2, 3, 5, 200)
_STATEMENT = re.compile(
    r"Found in logs stored before detection was enabled, by the look-back scan at (\S+) covering (\S+) to (\S+)\.")

type Cell = tuple[str, str, datetime]  # (service, message pattern, window start)


@dataclass(frozen=True)
class Scenario:
    hours: int
    threshold: int
    minutes: int
    until: datetime  # the moment of enabling
    records: tuple[dict[str, Any], ...]

    @property
    def start(self) -> datetime:
        return self.until - timedelta(hours=self.hours)


class Detection(NamedTuple):
    service: str
    pattern: str
    window_start: datetime
    record_count: int
    first_logged_at: datetime
    outcome: str
    from_look_back: bool
    records: tuple[uuid.UUID, ...]


def _iso(dt: datetime) -> str:
    return dt.astimezone(UTC).isoformat(timespec="seconds")


def _scenario(rng: random.Random, *, hours: int | None = None) -> Scenario:
    hours = rng.choice((1, 2, 6, 24)) if hours is None else hours
    threshold = rng.randint(2, 5)
    minutes = rng.choice((1, 2, 5))
    span = timedelta(minutes=minutes)
    # Enabled 15 to 45 minutes ago, a few seconds past a minute: never on a window boundary, and neither is its start.
    until = (datetime.now(UTC).replace(second=0, microsecond=0)
             - timedelta(minutes=rng.randint(15, 45)) + timedelta(seconds=rng.randint(1, 59),
                                                                  milliseconds=rng.randrange(1000)))
    start = until - timedelta(hours=hours)
    stored_before = until - timedelta(milliseconds=1)
    records: list[dict[str, Any]] = []

    def add(service: str, at: datetime, level: str = "Error", ingested_at: datetime | None = stored_before) -> None:
        records.append({"id": uuid.uuid4(), "at": at, "service": service, "level": level, "ingested_at": ingested_at,
                        "message": TEMPLATES[service].format(n=rng.randint(1, 99_999))})

    def spread(service: str, low: datetime, high: datetime, count: int, **kw: Any) -> None:
        """`count` records logged in [low, high)."""
        ms = (high - low) // timedelta(milliseconds=1)
        for _ in range(count):
            add(service, low + timedelta(milliseconds=rng.randrange(ms)), **kw)

    services = MAIN[: rng.randint(1, 2)]
    last = window_start(until, minutes)  # the window straddling the moment of enabling
    edge = window_start(start, minutes)  # the window straddling the look-back start

    # Inside: windows at the end of the period, below, at and above the threshold, with below-level records.
    for k in sorted(rng.sample(range(6), rng.randint(1, 3))):
        low = last - span * k
        high = min(low + span, until)
        for service in services:
            spread(service, low, high, rng.choice((0, threshold - 1, threshold, threshold + 2)),
                   level=rng.choice(MATCHING))
            spread(service, low, high, rng.randint(0, 2), level=rng.choice(BELOW_MINIMUM))
    add(services[0], until - timedelta(milliseconds=1))  # the last millisecond before enabling is inside

    # Edge: threshold records in the window straddling the start; only those from the start on are read.
    early = rng.randint(1, threshold - 1)
    spread(services[0], edge, start, early)
    add(services[0], start)  # logged exactly at the look-back start: inside
    spread(services[0], start, edge + span, threshold - early - 1)

    # Outside: a burst in the window before the start, and one stored before enabling but logged from enabling on.
    spread(services[-1], edge - span, edge, threshold + 1)
    add(FUTURE, until)
    spread(FUTURE, until, until + span * 2, threshold)

    # Late: one window in the period, stored at (the first record) or after enabling.
    late = last - span * rng.randint(1, 5)
    count = rng.choice((threshold - 1, threshold, threshold + 1))
    spread(LATE, late, late + span, 1, ingested_at=until)
    spread(LATE, late, late + span, count - 1, ingested_at=None)  # None: the insert's now(), after enabling

    rng.shuffle(records)
    return Scenario(hours=hours, threshold=threshold, minutes=minutes, until=until, records=tuple(records))


def _settings(sc: Scenario) -> dict[str, Any]:
    return {"minimum_level": "Error", "threshold": sc.threshold, "window_minutes": sc.minutes,
            "look_back_hours": sc.hours}


def _is_stored_before(r: dict[str, Any], sc: Scenario) -> bool:
    return r["ingested_at"] is not None and r["ingested_at"] < sc.until


def _look_back_records(sc: Scenario) -> list[dict[str, Any]]:
    """What the look-back scan must read: Matching_Records stored before enabling, logged in [start, until)."""
    return [r for r in sc.records
            if r["level"] in MATCHING and _is_stored_before(r, sc) and sc.start <= r["at"] < sc.until]


def _live_records(sc: Scenario) -> list[dict[str, Any]]:
    return [r for r in sc.records if r["level"] in MATCHING and not _is_stored_before(r, sc)]


def _cells(sc: Scenario) -> dict[Cell, list[dict[str, Any]]]:
    """Every stored Matching_Record of each (service, pattern, window), however it was stored."""
    cells: dict[Cell, list[dict[str, Any]]] = defaultdict(list)
    for r in sc.records:
        if r["level"] in MATCHING:
            cells[(r["service"], pattern(r["message"]), window_start(r["at"], sc.minutes))].append(r)
    return cells


def _expected(sc: Scenario) -> list[Detection]:
    """
    An independent count: each (window, service) the look-back records touch, then each one the live records touch,
    is counted whole; a pattern at or above the threshold is a burst. A group's first burst opens, later ones link.
    """
    cells = _cells(sc)
    seen: set[Cell] = set()
    opened: set[tuple[str, str]] = set()
    rows: list[Detection] = []
    for records, from_look_back in ((_look_back_records(sc), True), (_live_records(sc), False)):
        for start, service in sorted({(window_start(r["at"], sc.minutes), r["service"]) for r in records}):
            for key in sorted(k for k in cells if k[0] == service and k[2] == start):
                if len(cells[key]) < sc.threshold or key in seen:
                    continue
                seen.add(key)
                outcome = "LinkedOpen" if key[:2] in opened else "Opened"
                opened.add(key[:2])
                rows.append(Detection(
                    service=service, pattern=key[1], window_start=start, record_count=len(cells[key]),
                    first_logged_at=min(r["at"] for r in cells[key]), outcome=outcome,
                    from_look_back=from_look_back, records=tuple(sorted(r["id"] for r in cells[key]))))
    return sorted(rows, key=lambda d: (d.window_start, d.service, d.pattern))


def _stored(conn: psycopg.Connection[Any], project_id: uuid.UUID) -> list[Detection]:
    return sorted(
        (Detection(service=r["service"], pattern=r["message_pattern"], window_start=r["window_start"],
                   record_count=r["record_count"], first_logged_at=r["first_logged_at"], outcome=r["outcome"],
                   from_look_back=r["from_look_back"], records=tuple(sorted(r["log_record_ids"])))
         for r in detection_rows(conn, project_id)),
        key=lambda d: (d.window_start, d.service, d.pattern))


def _store(conn: psycopg.Connection[Any], sc: Scenario, name: str) -> uuid.UUID:
    """Store the records in a fresh project, then enable detection at `sc.until`."""
    project_id = seed_project(conn, name=name)
    insert_logs(conn, project_id, [dict(r) for r in sc.records])
    state = seed_detection(conn, project_id, look_back_until=sc.until, **_settings(sc))
    assert state is not None and state["look_back_due"] and state["look_back_state"] == "NotStarted", name
    return project_id


def _assert_incidents_dated_to_evidence(conn: psycopg.Connection[Any], sc: Scenario, project_id: uuid.UUID,
                                        started: datetime, finished: datetime, label: str) -> None:
    """Each opened incident starts at its burst's earliest record; look-back ones state the scan time and period."""
    cells = _cells(sc)
    incidents = {i["id"]: i for i in incidents_for(conn, project_id, source="auto:logs")}
    openers = [r for r in detection_rows(conn, project_id) if r["outcome"] == "Opened"]
    assert sorted(incidents) == sorted(r["incident_id"] for r in openers), label
    for row in openers:
        incident = incidents[row["incident_id"]]
        earliest = min(r["at"] for r in cells[(row["service"], row["message_pattern"], row["window_start"])])
        assert incident["occurred_at"] == earliest, f"{label}: {row['service']} {row['window_start']}"
        assert incident["occurred_at"] < sc.until, label  # the evidence's time, not the scan's
        statement = _STATEMENT.search(incident["description"])
        [created] = incident_events_for(conn, incident["id"])[:1]
        assert created["type"] == "incident.created" and created["payload"]["lookBack"] is row["from_look_back"]
        if not row["from_look_back"]:
            assert statement is None and "before detection was enabled" not in incident["description"], label
            continue
        assert statement is not None, f"{label}: {incident['description']}"
        scan_time, covered_from, covered_to = statement.groups()
        assert (covered_from, covered_to) == (_iso(sc.start), _iso(sc.until)), label
        assert started.replace(microsecond=0) <= datetime.fromisoformat(scan_time) <= finished, label


def _run_and_check(conn: psycopg.Connection[Any], sc: Scenario, label: str, cap: int) -> None:
    project_id = _store(conn, sc, label)
    started = datetime.now(UTC)
    results = run_detection_until_idle(conn, project_id, limits=detection_limits(max_records=cap),
                                       max_cycles=len(sc.records) + 10)
    finished = datetime.now(UTC)
    assert results and all(r.status == "completed" and r.error is None for r in results), f"{label}: {results}"
    assert not results[-1].pending and all(r.records_scanned <= cap for r in results), f"{label}: {results}"

    expected = _expected(sc)
    assert _stored(conn, project_id) == expected, label
    look_back = _look_back_records(sc)
    state = detector_state(conn, project_id)
    assert state is not None and not state["look_back_due"], label
    assert state["look_back_scanned"] == sum(r.look_back_scanned for r in results) == len(look_back), label
    assert state["look_back_opened"] == sum(1 for d in expected if d.from_look_back and d.outcome == "Opened")
    assert state["records_scanned_total"] == len(look_back) + len(_live_records(sc)), label
    if sc.hours == 0:
        assert all(r.look_back_state == "Skipped" for r in results), f"{label}: {results}"
        assert (state["look_back_state"], state["look_back_from"], state["look_back_scanned"]) == ("Skipped", None, 0)
        assert not any(d.from_look_back for d in expected), label
    else:
        assert results[-1].look_back_state == "Completed", f"{label}: {results}"
        assert (state["look_back_state"], state["look_back_from"], state["look_back_until"]) == \
            ("Completed", sc.start, sc.until), label
        # The window straddling the start is counted whole, including the records logged before the start.
        edge = window_start(sc.start, sc.minutes)
        [straddling] = [d for d in expected if d.service == MAIN[0] and d.window_start == edge]
        assert straddling.from_look_back and straddling.first_logged_at < sc.start, label
        # Nothing is found outside the period: the window before the start, or records logged from enabling on.
        assert not [d for d in expected if d.window_start < edge or d.service == FUTURE], label
    _assert_incidents_dated_to_evidence(conn, sc, project_id, started, finished, label)


def test_look_back_reads_the_records_of_the_period_and_dates_incidents_to_the_earliest_record(
        conn: psycopg.Connection[Any]) -> None:
    rng = random.Random(SEED)
    for round_no in range(ROUNDS):
        sc = _scenario(rng)
        cap = rng.choice(CAPS)
        _run_and_check(conn, sc, f"look-back round {round_no}, {sc.hours} h, cap {cap}", cap)


def test_a_look_back_of_zero_hours_is_skipped_and_reads_no_stored_record(conn: psycopg.Connection[Any]) -> None:
    rng = random.Random(SEED + 1)
    for round_no in range(2):
        sc = _scenario(rng, hours=0)
        # Stored records that a look-back would turn into a burst exist; with 0 hours none is read.
        assert any(len([r for r in rs if _is_stored_before(r, sc)]) >= sc.threshold for rs in _cells(sc).values())
        cap = rng.choice(CAPS)
        _run_and_check(conn, sc, f"zero look-back round {round_no}, cap {cap}", cap)


def test_disabling_during_a_look_back_stops_it_within_one_cycle(conn: psycopg.Connection[Any]) -> None:
    rng = random.Random(SEED + 2)
    limits = detection_limits(max_records=1)
    for round_no in range(ROUNDS):
        sc = _scenario(rng)
        total = len(_look_back_records(sc))
        assert total >= 2
        during_cycle = rng.random() < 0.5
        label = f"stop round {round_no}, {'during a cycle' if during_cycle else 'between cycles'}"
        project_id = _store(conn, sc, label)
        started = datetime.now(UTC)

        cycles = rng.randint(1, total - 1)
        for _ in range(cycles):
            result = run_detection_cycle(conn, project_id, limits=limits)
            assert result is not None and result.status == "completed", f"{label}: {result}"
            assert result.look_back_state == "Running" and result.pending and result.look_back_scanned == 1, label
        state = detector_state(conn, project_id)
        assert state is not None and state["look_back_state"] == "Running" and state["look_back_due"], label
        assert state["look_back_scanned"] == cycles, label
        found = detection_rows(conn, project_id)

        if during_cycle:  # the cycle already holds the lease when detection is turned off
            make_detection_due(conn, project_id)
            claimed = claim_next_detection(conn, DETECTOR_WORKER, limits.lease_seconds)
            assert claimed is not None and claimed.project_id == project_id, label
            seed_detection(conn, project_id, enabled=False, **_settings(sc))
            result = run_cycle(conn, claimed, DETECTOR_WORKER, limits)
            assert (result.status, result.look_back_state, result.records_scanned, result.incidents_opened) == \
                ("stopped", "Stopped", 0, 0), f"{label}: {result}"
        else:  # turned off between cycles: the next claim attempt records the stop and claims nothing
            seed_detection(conn, project_id, enabled=False, **_settings(sc))
            assert run_detection_cycle(conn, project_id, limits=limits) is None, label
        finished = datetime.now(UTC)

        state = detector_state(conn, project_id)
        assert state is not None, label
        assert (state["look_back_state"], state["look_back_due"], state["locked_by"]) == ("Stopped", False, None), label
        assert state["look_back_scanned"] == cycles, label
        # Stopped stays stopped: a disabled project is not claimed and nothing more is read or written.
        assert run_detection_cycle(conn, project_id, limits=limits) is None, label
        assert detection_rows(conn, project_id) == found, label
        state = detector_state(conn, project_id)
        assert state is not None and state["look_back_state"] == "Stopped" and state["look_back_scanned"] == cycles
        _assert_incidents_dated_to_evidence(conn, sc, project_id, started, finished, label)
