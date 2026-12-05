"""
Property 6: bursts are batch- and run-invariant (task 4.7).

A seeded random.Random builds record sets over a few services, message patterns and UTC windows, with counts below,
at and above the threshold, plus records below the minimum level. Each set is stored in fresh projects and processed
whole (one unbounded cycle), with small per-cycle record caps, and split into ingestion batches with detection run
after each batch. The projects must end with the same detection records, incidents and incident events, and the whole
run must match an independent count of the stored records. A second run and a second look-back over the same records
must add nothing. All data is test data in throwaway projects.

What the comparison holds fixed, because the detector depends on it:
- Records arrive in logged order: record ids (and so the order inside one ingestion batch) follow logged time, as a
  log shipper sends them. Arrival order decides which burst of a group opens the incident and which ones link to it.
- A detection record is written once, when its window first reaches the threshold; records that arrive later for the
  same window are not added to it. The generated batches therefore deliver at most threshold - 1 records of a burst
  before the batch that completes its window, and windows complete in time order.

**Validates: Requirements 3.5, 3.6, 3.7, 4.4, 6.3, 6.6, 6.8, 10.2**
"""

from __future__ import annotations

import random
import re
import uuid
from collections import defaultdict
from collections.abc import Sequence
from dataclasses import dataclass
from datetime import UTC, datetime, timedelta
from typing import Any, NamedTuple

import psycopg

from hauntops_worker.detection import (
    CycleResult,
    DetectionLimits,
    idempotency_key,
    level_rank,
    pattern,
    window_start,
)
from tests.conftest import (
    _all,
    burst_records,
    detection_limits,
    detection_rows,
    incident_events_for,
    incidents_for,
    insert_logs,
    run_detection_until_idle,
    seed_detection,
    seed_project,
)

SEED = 46
ROUNDS = 4
SERVICES = ("orders", "payments", "inventory", "checkout-api")
TEMPLATES = (
    "Payment gateway timeout after {n} ms",
    "Connection refused: db-primary:{n}",
    "Inventory reservation failed for order {n}",
    "NullReferenceException in OrderService.Place (attempt {n})",
)
MATCHING = ("Error", "Fatal")  # every scenario uses minimum level Error
BELOW_MINIMUM = ("Debug", "Info", "Warn")
SMALL_CAPS = (1, 2, 3, 5, 8)
UNBOUNDED = 100_000
_UUID = re.compile(r"\b[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}\b")
_SCAN_TIME = re.compile(r"by the look-back scan at \S+ covering")

type GroupWindow = tuple[str, str, datetime]  # (service, message pattern, window start)


@dataclass(frozen=True)
class Scenario:
    origin: str
    threshold: int
    minutes: int
    registered: tuple[str, ...]
    window_starts: tuple[datetime, ...]
    records: tuple[dict[str, Any], ...]  # sorted by logged time; a record's index is its position
    look_back_from: datetime | None = None  # look-back scenarios: records are stored before enabling
    look_back_until: datetime | None = None


class Detection(NamedTuple):
    """A detection record with project-specific ids replaced: its incident by the burst that opened it, its log
    records by their index in the scenario."""

    service: str
    pattern: str
    window_start: datetime
    window_end: datetime
    window_minutes: int
    threshold: int
    record_count: int
    highest_level: str
    first_logged_at: datetime
    last_logged_at: datetime
    outcome: str
    from_look_back: bool
    origin: str
    incident: GroupWindow | str | None
    records: tuple[int, ...]


class Incident(NamedTuple):
    opened_by: GroupWindow
    title: str
    description: str
    severity: str
    status: str
    source: str
    origin: str
    occurred_at: datetime
    service: str | None
    events: tuple[tuple[str, str, dict[str, Any]], ...]  # (type, origin, payload without the detection record id)


class Snapshot(NamedTuple):
    detections: list[Detection]
    incidents: list[Incident]


def _base() -> datetime:
    """Three hours ago on the hour: aligned to every window length used and inside a 24-hour look-back."""
    return datetime.now(UTC).replace(minute=0, second=0, microsecond=0) - timedelta(hours=3)


def _scenario(rng: random.Random, base: datetime, *, look_back: bool) -> Scenario:
    threshold = rng.randint(2, 5)
    minutes = rng.choice((1, 2, 5))
    services = rng.sample(SERVICES, rng.randint(1, 2))
    templates = rng.sample(TEMPLATES, rng.randint(1, 2))
    starts = [base + timedelta(minutes=minutes * k) for k in sorted(rng.sample(range(8), rng.randint(2, 4)))]
    span_ms = minutes * 60_000
    raw: list[tuple[datetime, str, str, str]] = []

    def add(start: datetime, service: str, template: str, level: str, low_ms: int = 0, high_ms: int = span_ms) -> None:
        at = start + timedelta(milliseconds=rng.randrange(low_ms, high_ms))
        raw.append((at, service, template.format(n=rng.randint(1, 99_999)), level))

    for start in starts:
        for service in services:
            for template in templates:
                count = rng.choice((0, rng.randint(1, threshold - 1), threshold - 1, threshold,
                                    threshold + rng.randint(1, 3)))
                for _ in range(count):
                    add(start, service, template, rng.choice(("Error", "Error", "Fatal")))
                for _ in range(rng.randint(0, 2)):
                    add(start, service, template, rng.choice(BELOW_MINIMUM))

    look_back_from = look_back_until = None
    if look_back:
        # The look-back start falls inside the first or second window. One burst always straddles it: some of its
        # records are logged before the start, so they are never read by the scan but counted with their window.
        edge = starts[rng.randrange(min(2, len(starts)))]
        look_back_from = edge + timedelta(seconds=rng.randint(1, minutes * 60 - 1))
        look_back_until = look_back_from + timedelta(hours=1)
        cut_ms = (look_back_from - edge) // timedelta(milliseconds=1)
        before = rng.randint(1, threshold - 1)
        for i in range(threshold):
            add(edge, services[0], templates[0], "Error", *((0, cut_ms) if i < before else (cut_ms, span_ms)))

    raw.sort(key=lambda r: r[0])
    stored = {"ingested_at": look_back_until - timedelta(minutes=1)} if look_back_until else {}
    return Scenario(
        origin=rng.choice(("Demo", "Live")),
        threshold=threshold,
        minutes=minutes,
        registered=tuple(s for s in services if rng.random() < 0.5),
        window_starts=tuple(starts),
        records=tuple({"at": at, "service": s, "message": m, "level": lv, **stored} for at, s, m, lv in raw),
        look_back_from=look_back_from,
        look_back_until=look_back_until,
    )


def _cells(sc: Scenario) -> dict[GroupWindow, list[int]]:
    """Indices of the Matching_Records of each (service, pattern, window), in logged order."""
    cells: dict[GroupWindow, list[int]] = defaultdict(list)
    for i, r in enumerate(sc.records):
        if r["level"] in MATCHING:
            cells[(r["service"], pattern(r["message"]), window_start(r["at"], sc.minutes))].append(i)
    return cells


def _scanned(sc: Scenario) -> int:
    """How many Matching_Records the detector reads: all of them live, those from the look-back start otherwise."""
    return sum(1 for r in sc.records
               if r["level"] in MATCHING and (sc.look_back_from is None or r["at"] >= sc.look_back_from))


def _expected(sc: Scenario) -> list[Detection]:
    """The detection records an independent count of the scenario gives (no open limit is reached: <= 4 groups)."""
    cells = _cells(sc)
    touched = {(window_start(r["at"], sc.minutes), r["service"]) for r in sc.records
               if r["level"] in MATCHING and (sc.look_back_from is None or r["at"] >= sc.look_back_from)}
    bursts = sorted(k for k, idx in cells.items() if len(idx) >= sc.threshold and (k[2], k[0]) in touched)
    opener: dict[tuple[str, str], datetime] = {}
    rows: list[Detection] = []
    for service, message_pattern, start in bursts:  # sorted by group, then window: a group's first burst opens
        first = opener.setdefault((service, message_pattern), start)
        idx = cells[(service, message_pattern, start)]
        records = [sc.records[i] for i in idx]
        rows.append(Detection(
            service=service, pattern=message_pattern, window_start=start,
            window_end=start + timedelta(minutes=sc.minutes), window_minutes=sc.minutes, threshold=sc.threshold,
            record_count=len(idx), highest_level=max((r["level"] for r in records), key=level_rank),
            first_logged_at=min(r["at"] for r in records), last_logged_at=max(r["at"] for r in records),
            outcome="Opened" if first == start else "LinkedOpen", from_look_back=sc.look_back_from is not None,
            origin=sc.origin, incident=(service, message_pattern, first), records=tuple(idx)))
    return rows


def _batches(rng: random.Random, sc: Scenario, count: int) -> list[int]:
    """
    An ingestion batch for every record. Each window completes in one batch, in time order. A burst's records arrive
    in that batch, except at most threshold - 1 of them in earlier ones; every other record goes to any batch.
    """
    completes = dict(zip(sc.window_starts, sorted(rng.randrange(count) for _ in sc.window_starts), strict=True))
    batch_of = [rng.randrange(count) if r["level"] not in MATCHING else 0 for r in sc.records]
    cells = _cells(sc)
    for key in sorted(cells):
        idx = cells[key]
        done = completes[key[2]]
        if len(idx) < sc.threshold:
            for i in idx:
                batch_of[i] = rng.randrange(count)
            continue
        order = list(idx)
        rng.shuffle(order)
        early = rng.randint(0, sc.threshold - 1) if done else 0
        for i in order[:early]:
            batch_of[i] = rng.randrange(done)
        for i in order[early:]:
            batch_of[i] = done
    return batch_of


def _settings(sc: Scenario) -> dict[str, Any]:
    return {"minimum_level": "Error", "threshold": sc.threshold, "window_minutes": sc.minutes,
            "look_back_hours": 1 if sc.look_back_until is not None else 0}


def _drain(conn: psycopg.Connection[Any], project_id: uuid.UUID, limits: DetectionLimits,
           records: int) -> list[CycleResult]:
    results = run_detection_until_idle(conn, project_id, limits=limits, max_cycles=records + 10)
    assert results, "the project was not claimed"
    assert all(r.status == "completed" and r.error is None for r in results), results
    assert not results[-1].pending
    return results


def _process(conn: psycopg.Connection[Any], sc: Scenario, name: str, limits: DetectionLimits,
             batch_of: Sequence[int] | None = None) -> tuple[uuid.UUID, dict[uuid.UUID, int], list[CycleResult]]:
    """
    Store the scenario in a fresh project and run detection until idle: live records after enabling, one run per
    ingestion batch; look-back records before enabling. Record ids follow the scenario order inside the project.
    """
    project_id = seed_project(conn, origin=sc.origin, services=sc.registered, name=name)
    prefix = uuid.uuid4().int >> 32 << 32
    rows = [{**r, "id": uuid.UUID(int=prefix | (i + 1)), "origin": sc.origin} for i, r in enumerate(sc.records)]
    index_of = {r["id"]: i for i, r in enumerate(rows)}
    results: list[CycleResult] = []
    if sc.look_back_until is None:
        seed_detection(conn, project_id, **_settings(sc))
        batches = list(batch_of) if batch_of is not None else [0] * len(rows)
        for b in range(max(batches, default=0) + 1):
            batch = [r for r, rb in zip(rows, batches, strict=True) if rb == b]
            if batch:
                insert_logs(conn, project_id, batch)
            results += _drain(conn, project_id, limits, len(rows))
    else:
        insert_logs(conn, project_id, rows)
        seed_detection(conn, project_id, look_back_until=sc.look_back_until, **_settings(sc))
        results = _drain(conn, project_id, limits, len(rows))
    return project_id, index_of, results


def _normalise(description: str, index_of: dict[uuid.UUID, int]) -> str:
    """Replace record ids by their scenario index and the look-back scan time, which differ between projects."""
    def record(m: re.Match[str]) -> str:
        index = index_of.get(uuid.UUID(m.group()))
        return m.group() if index is None else f"<record {index}>"
    return _SCAN_TIME.sub("by the look-back scan at <scan time> covering", _UUID.sub(record, description))


def _snapshot(conn: psycopg.Connection[Any], project_id: uuid.UUID, index_of: dict[uuid.UUID, int]) -> Snapshot:
    rows = detection_rows(conn, project_id)
    opened: dict[uuid.UUID, GroupWindow] = {r["incident_id"]: (r["service"], r["message_pattern"], r["window_start"])
                                            for r in rows if r["outcome"] == "Opened"}
    detections = sorted(
        (Detection(
            service=r["service"], pattern=r["message_pattern"], window_start=r["window_start"],
            window_end=r["window_end"], window_minutes=r["window_minutes"], threshold=r["threshold"],
            record_count=r["record_count"], highest_level=r["highest_level"], first_logged_at=r["first_logged_at"],
            last_logged_at=r["last_logged_at"], outcome=r["outcome"], from_look_back=r["from_look_back"],
            origin=r["origin"],
            incident=None if r["incident_id"] is None else opened.get(r["incident_id"], "not opened by a burst"),
            records=tuple(sorted(index_of.get(i, -1) for i in r["log_record_ids"])))
         for r in rows),
        key=lambda d: (d.service, d.pattern, d.window_start))
    names = {s["id"]: s["name"] for s in _all(conn, "SELECT id, name FROM project_services WHERE project_id = %s",
                                              project_id)}
    incidents: list[Incident] = []
    for incident in incidents_for(conn, project_id):
        key = opened.get(incident["id"])
        assert key is not None, f"incident {incident['id']} has no detection record that opened it"
        assert incident["idempotency_key"] == idempotency_key(project_id, *key)
        events = incident_events_for(conn, incident["id"])
        assert all(e["outbox_count"] == 1 for e in events)
        incidents.append(Incident(
            opened_by=key, title=incident["title"], description=_normalise(incident["description"], index_of),
            severity=incident["severity"], status=incident["status"], source=incident["source"],
            origin=incident["origin"], occurred_at=incident["occurred_at"], service=names.get(incident["service_id"]),
            events=tuple((e["type"], e["origin"], {k: v for k, v in e["payload"].items() if k != "detectionRecordId"})
                         for e in events)))
    incidents.sort(key=lambda i: i.opened_by)
    return Snapshot(detections=detections, incidents=incidents)


def _assert_matches_count(snapshot: Snapshot, sc: Scenario, label: str) -> None:
    """Bursts are exactly the windows at or above the threshold; below it nothing is opened or linked."""
    expected = _expected(sc)
    assert snapshot.detections == expected, label
    openers = [d for d in expected if d.outcome == "Opened"]
    assert [i.opened_by for i in snapshot.incidents] == [(d.service, d.pattern, d.window_start) for d in openers]
    for incident, d in zip(snapshot.incidents, openers, strict=True):
        links = sum(1 for x in expected if x.incident == incident.opened_by and x.outcome == "LinkedOpen")
        assert [e[0] for e in incident.events] == ["incident.created"] + ["incident.detection_linked"] * links, label
        assert incident.occurred_at == d.first_logged_at, label
        assert incident.severity == ("Critical" if d.highest_level == "Fatal" else "High"), label
        assert (incident.status, incident.source, incident.origin) == ("Open", "auto:logs", sc.origin), label
        assert incident.service == (d.service if d.service in sc.registered else None), label


def _assert_reprocessing_adds_nothing(conn: psycopg.Connection[Any], sc: Scenario, project_id: uuid.UUID,
                                      index_of: dict[uuid.UUID, int], expected: Snapshot, label: str) -> None:
    """A second run, then a second look-back over the same records, open, link and record nothing new."""
    def nothing_new(results: list[CycleResult]) -> bool:
        return all(r.incidents_opened == 0 and r.bursts_linked == 0 and r.bursts_limited == 0 for r in results)

    again = _drain(conn, project_id, detection_limits(), len(sc.records))
    assert nothing_new(again) and sum(r.records_scanned for r in again) == 0, f"{label}: second run {again}"
    assert _snapshot(conn, project_id, index_of) == expected, f"{label}: second run"

    settings = _settings(sc)
    seed_detection(conn, project_id, enabled=False, **settings)
    if sc.look_back_until is None:  # live records: look back 24 hours from now, over every stored record
        state = seed_detection(conn, project_id, **(settings | {"look_back_hours": 24}))
    else:  # the same look-back period as the first scan
        state = seed_detection(conn, project_id, look_back_until=sc.look_back_until, **settings)
    assert state is not None and state["look_back_due"]
    second = _drain(conn, project_id, detection_limits(), len(sc.records))
    assert second[-1].look_back_state == "Completed", f"{label}: second look-back {second}"
    assert sum(r.look_back_scanned for r in second) == _scanned(sc), f"{label}: second look-back {second}"
    assert nothing_new(second), f"{label}: second look-back {second}"
    assert _snapshot(conn, project_id, index_of) == expected, f"{label}: second look-back"


def test_live_bursts_are_the_same_whole_in_small_cycles_and_in_ingestion_batches(
        conn: psycopg.Connection[Any]) -> None:
    rng = random.Random(SEED)
    base = _base()
    for round_no in range(ROUNDS):
        sc = _scenario(rng, base, look_back=False)
        label = f"live round {round_no}"

        whole_id, whole_index, whole_results = _process(conn, sc, f"{label} whole",
                                                        detection_limits(max_records=UNBOUNDED))
        assert len(whole_results) == 1, f"{label}: the unbounded run took {len(whole_results)} cycles"
        whole = _snapshot(conn, whole_id, whole_index)
        _assert_matches_count(whole, sc, label)

        cap = rng.choice(SMALL_CAPS)
        capped_id, capped_index, capped_results = _process(conn, sc, f"{label} cap {cap}",
                                                           detection_limits(max_records=cap))
        assert all(r.records_scanned <= cap for r in capped_results), f"{label}: cap {cap}"
        assert sum(r.records_scanned for r in capped_results) == _scanned(sc), f"{label}: cap {cap}"
        assert _snapshot(conn, capped_id, capped_index) == whole, f"{label}: cap {cap}"

        count = rng.randint(2, 4)
        batch_of = _batches(rng, sc, count)
        batch_cap = rng.choice((*SMALL_CAPS, 200))
        batched_id, batched_index, batched_results = _process(conn, sc, f"{label} {count} batches",
                                                              detection_limits(max_records=batch_cap), batch_of)
        assert sum(r.records_scanned for r in batched_results) == _scanned(sc), f"{label}: batches {batch_of}"
        assert _snapshot(conn, batched_id, batched_index) == whole, f"{label}: batches {batch_of}, cap {batch_cap}"

        _assert_reprocessing_adds_nothing(conn, sc, capped_id, capped_index, whole, f"{label} cap {cap}")
        _assert_reprocessing_adds_nothing(conn, sc, batched_id, batched_index, whole, f"{label} batches")


def test_look_back_bursts_are_the_same_whole_and_in_small_cycles_with_edge_windows_counted_whole(
        conn: psycopg.Connection[Any]) -> None:
    rng = random.Random(SEED + 1)
    base = _base()
    for round_no in range(ROUNDS):
        sc = _scenario(rng, base, look_back=True)
        assert sc.look_back_from is not None
        label = f"look-back round {round_no}"

        whole_id, whole_index, whole_results = _process(conn, sc, f"{label} whole",
                                                        detection_limits(max_records=UNBOUNDED))
        assert [r.look_back_state for r in whole_results] == ["Completed"], f"{label}: {whole_results}"
        whole = _snapshot(conn, whole_id, whole_index)
        _assert_matches_count(whole, sc, label)
        assert any(sc.records[i]["at"] < sc.look_back_from for d in whole.detections for i in d.records), \
            f"{label}: no burst straddles the look-back start"

        cap = rng.choice(SMALL_CAPS)
        capped_id, capped_index, capped_results = _process(conn, sc, f"{label} cap {cap}",
                                                           detection_limits(max_records=cap))
        assert capped_results[-1].look_back_state == "Completed", f"{label}: cap {cap}"
        assert all(r.look_back_scanned <= cap for r in capped_results), f"{label}: cap {cap}"
        assert sum(r.look_back_scanned for r in capped_results) == _scanned(sc), f"{label}: cap {cap}"
        assert _snapshot(conn, capped_id, capped_index) == whole, f"{label}: cap {cap}"

        _assert_reprocessing_adds_nothing(conn, sc, capped_id, capped_index, whole, f"{label} cap {cap}")


def test_a_window_reaching_the_threshold_only_after_a_later_batch_becomes_a_burst(
        conn: psycopg.Connection[Any]) -> None:
    start = window_start(_base() + timedelta(minutes=20), 5)
    project_id = seed_project(conn, services=("orders",))
    seed_detection(conn, project_id, threshold=5, window_minutes=5, look_back_hours=0)
    limits = detection_limits()

    def nothing_yet() -> None:
        assert detection_rows(conn, project_id) == []
        assert incidents_for(conn, project_id) == []
        assert _all(conn, "SELECT id FROM incident_events WHERE project_id = %s", project_id) == []

    # Batch 1: three matching records, three below the minimum level, and a burst of another service one short.
    first = insert_logs(conn, project_id,
                        burst_records("orders", "Payment gateway timeout after 5000 ms",
                                      start + timedelta(seconds=10), 3)
                        + burst_records("orders", "Payment gateway timeout after 5000 ms",
                                        start + timedelta(seconds=20), 3, level="Warn")
                        + burst_records("payments", "Connection refused: db-primary:5432", start, 4))
    _drain(conn, project_id, limits, 20)
    nothing_yet()

    # Batch 2: a fourth matching record, and the other service's fifth record in the next window.
    second = insert_logs(conn, project_id,
                         burst_records("orders", "Payment gateway timeout after 37 ms", start + timedelta(minutes=2), 1)
                         + burst_records("payments", "Connection refused: db-primary:6432",
                                         start + timedelta(minutes=6), 1))
    _drain(conn, project_id, limits, 20)
    nothing_yet()

    # Batch 3: the fifth matching record of the window, at its last second.
    third = insert_logs(conn, project_id,
                        burst_records("orders", "Payment gateway timeout after 120 ms",
                                      start + timedelta(minutes=4, seconds=59), 1, level="Fatal"))
    results = _drain(conn, project_id, limits, 20)
    assert sum(r.incidents_opened for r in results) == 1

    [row] = detection_rows(conn, project_id)
    assert (row["service"], row["message_pattern"], row["window_start"], row["record_count"], row["outcome"],
            row["highest_level"]) == ("orders", pattern("Payment gateway timeout after 5000 ms"), start, 5, "Opened",
                                      "Fatal")
    assert row["log_record_ids"] == sorted(first[:3] + second[:1] + third)
    [incident] = incidents_for(conn, project_id)
    assert incident["id"] == row["incident_id"]
    assert incident["occurred_at"] == start + timedelta(seconds=10)
    assert incident["severity"] == "Critical"
    assert [e["type"] for e in incident_events_for(conn, incident["id"])] == ["incident.created"]
    assert [e["type"] for e in _all(conn, "SELECT type FROM incident_events WHERE project_id = %s",
                                    project_id)] == ["incident.created"]
