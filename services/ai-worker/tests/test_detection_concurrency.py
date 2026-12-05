"""
Property 7: one incident per burst under repetition and concurrency (task 4.8).

Modelled on test_jobs.test_concurrent_workers_claim_a_job_exactly_once: threads with their own connections meet at
a barrier. One thread claims the project and runs a cycle through the lease; the other writes the same burst with
`write_burst`, which skips the lease check, so only the unique constraints keep the two apart. Inputs come from a
seeded random.Random, so every run exercises the same cases. All data is test data in throwaway projects.

**Validates: Requirements 4.2, 4.3, 4.5, 10.3**
"""

from __future__ import annotations

import random
import re
import threading
import time
import uuid
from concurrent.futures import ThreadPoolExecutor
from datetime import UTC, datetime, timedelta, timezone
from typing import Any

import psycopg
from psycopg.rows import dict_row

from hauntops_worker.detection import (
    Burst,
    BurstOutcome,
    BurstRecord,
    ClaimedDetection,
    CycleResult,
    DetectionLimits,
    DetectionSettings,
    claim_next_detection,
    idempotency_key,
    pattern,
    run_cycle,
    window_start,
    write_burst,
)
from tests.conftest import (
    _all,
    burst_records,
    detection_limits,
    detection_rows,
    detector_state,
    incident_events_for,
    incidents_for,
    insert_logs,
    make_detection_due,
    seed_detection,
    seed_project,
)

SEED = 48
ROUNDS = 6
BASE = datetime(2026, 1, 15, 10, 0, tzinfo=UTC)
SERVICES = ("orders", "payments", "inventory", "checkout-api")
MESSAGES = (
    "Payment gateway timeout after 3000 ms",
    "NullReferenceException in OrderService.Place",
    "Connection refused: db-primary:5432",
    "Inventory reservation failed for order 81723",
)
KEY_FORMAT = re.compile(r"^auto:logs:[0-9a-f]{64}$")


def _stored_burst(conn: psycopg.Connection[Any], project_id: uuid.UUID, service: str, start: datetime,
                  minutes: int) -> Burst:
    """The burst as the detector would build it, from the stored records of one service and window."""
    rows = _all(conn,
                """SELECT id, logged_at, level, message, origin FROM log_records
                   WHERE project_id = %s AND service = %s AND logged_at >= %s AND logged_at < %s
                   ORDER BY logged_at, id""",
                project_id, service, start, start + timedelta(minutes=minutes))
    records = [BurstRecord(id=r["id"], logged_at=r["logged_at"], level=r["level"], message=r["message"],
                           origin=r["origin"]) for r in rows]
    return Burst.from_records(service, start, minutes, records)


def _race(database_url: str, bypass_claim: ClaimedDetection, burst: Burst, limits: DetectionLimits,
          bypass_delay: float) -> tuple[CycleResult | None, BurstOutcome]:
    """
    Two threads, each with its own connection, start together at a barrier: one claims the project and runs a cycle
    through the lease, the other writes the burst directly (no lease). An exception in either is re-raised here.
    """
    barrier = threading.Barrier(2)

    def through_lease() -> CycleResult | None:
        with psycopg.connect(database_url, row_factory=dict_row) as c:
            barrier.wait(timeout=30)
            claimed = claim_next_detection(c, "lease-worker", limits.lease_seconds)
            return run_cycle(c, claimed, "lease-worker", limits) if claimed is not None else None

    def bypassing_lease() -> BurstOutcome:
        with psycopg.connect(database_url, row_factory=dict_row) as c:
            barrier.wait(timeout=30)
            time.sleep(bypass_delay)
            return write_burst(c, bypass_claim, burst, from_look_back=False, may_open=True, registered_services={},
                               scan_time=datetime.now(UTC))

    with ThreadPoolExecutor(max_workers=2) as pool:
        lease_future = pool.submit(through_lease)
        bypass_future = pool.submit(bypassing_lease)
        return lease_future.result(timeout=60), bypass_future.result(timeout=60)


def test_lease_and_bypass_race_end_with_one_incident_and_one_detection_record(
        conn: psycopg.Connection[Any], database_url: str) -> None:
    rng = random.Random(SEED)
    winners: set[str] = set()
    for round_no in range(ROUNDS):
        minutes = rng.choice((1, 5, 15))
        threshold = rng.randint(2, 8)
        count = threshold + rng.randint(0, 5)
        service = rng.choice(SERVICES)
        message = rng.choice(MESSAGES)
        start = window_start(BASE + timedelta(hours=round_no, minutes=rng.randrange(0, 60)), minutes)
        first_at = start + timedelta(seconds=rng.randrange(0, minutes * 60 - count))
        bypass_delay = rng.choice((0.0, 0.0, 0.02, 0.05))

        project_id = seed_project(conn, services=(service,), name=f"concurrency round {round_no}")
        seed_detection(conn, project_id, threshold=threshold, window_minutes=minutes, look_back_hours=0)
        record_ids = insert_logs(conn, project_id, burst_records(service, message, first_at, count))  # live records
        burst = _stored_burst(conn, project_id, service, start, minutes)
        assert burst.record_count == count
        settings = DetectionSettings(enabled=True, threshold=threshold, window_minutes=minutes, look_back_hours=0)
        bypass_claim = ClaimedDetection(project_id=project_id, project_origin="Demo", settings=settings)
        limits = detection_limits()
        make_detection_due(conn, project_id)

        cycle, bypass = _race(database_url, bypass_claim, burst, limits, bypass_delay)

        # Both attempts finished without an error (an exception in either thread fails the test); exactly one of
        # them opened the incident.
        assert cycle is not None, f"round {round_no}: the project was not claimed"
        assert cycle.status == "completed" and cycle.error is None
        assert bypass in ("Opened", "AlreadyDone")
        lease_opened = cycle.incidents_opened == 1
        bypass_opened = bypass == "Opened"
        assert cycle.incidents_opened in (0, 1)
        assert lease_opened != bypass_opened, f"round {round_no}: cycle {cycle!r}, bypass {bypass}"
        winners.add("lease" if lease_opened else "bypass")

        # The loser records no error.
        state = detector_state(conn, project_id)
        assert state is not None
        assert state["last_error"] is None and state["last_error_at"] is None
        assert state["locked_by"] is None

        incidents = incidents_for(conn, project_id)
        assert len(incidents) == 1, f"round {round_no}: {len(incidents)} incidents"
        incident = incidents[0]
        assert incident["source"] == "auto:logs"
        assert incident["idempotency_key"] == idempotency_key(project_id, service, pattern(message), start)

        records = detection_rows(conn, project_id)
        assert len(records) == 1, f"round {round_no}: {len(records)} detection records"
        assert records[0]["incident_id"] == incident["id"]
        assert records[0]["outcome"] == "Opened"
        assert records[0]["log_record_ids"] == sorted(record_ids)
        assert [e["type"] for e in incident_events_for(conn, incident["id"])] == ["incident.created"]

        # Repetition: writing the burst again changes nothing and is not an error.
        assert write_burst(conn, bypass_claim, burst, from_look_back=False, may_open=True, registered_services={},
                           scan_time=datetime.now(UTC)) == "AlreadyDone"
        assert len(incidents_for(conn, project_id)) == 1
        assert len(detection_rows(conn, project_id)) == 1

    assert winners, "no round produced a winner"


def test_idempotency_key_is_deterministic_and_distinct_across_seeded_inputs() -> None:
    rng = random.Random(SEED)
    projects = [uuid.UUID(int=rng.getrandbits(128), version=4) for _ in range(3)]
    inputs: set[tuple[uuid.UUID, str, str, datetime]] = set()
    while len(inputs) < 300:
        minutes = rng.choice((1, 5, 15, 60))
        at = BASE + timedelta(seconds=rng.randrange(0, 7 * 24 * 3600))
        inputs.add((rng.choice(projects), rng.choice(SERVICES), pattern(rng.choice(MESSAGES)),
                    window_start(at, minutes)))

    keys = {item: idempotency_key(*item) for item in inputs}
    assert len(set(keys.values())) == len(inputs), "two different (project, service, pattern, window) share a key"

    offset = timezone(timedelta(hours=5, minutes=30))
    for (project_id, service, message_pattern, start), key in keys.items():
        assert KEY_FORMAT.match(key), key
        assert idempotency_key(project_id, service, message_pattern, start) == key
        # The same instant written in another offset is the same window, so the same key.
        assert idempotency_key(project_id, service, message_pattern, start.astimezone(offset)) == key
