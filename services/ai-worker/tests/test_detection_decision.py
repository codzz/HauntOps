"""
Property 8: the open/link/cooldown decision is a pure function of incident state.

`decide` is checked against an independent oracle over seeded random statuses (Open, Investigating, Resolved,
reopened, Resolved without a resolution time) and window starts before, at and after resolution plus cooldown.
A database case through `run_cycle` shows that a manual or webhook incident with the same text is never matched.
All data is test data in throwaway projects.

**Validates: Requirements 4.1, 5.1, 5.3, 5.4, 5.5, 5.6**
"""

from __future__ import annotations

import random
import uuid
from datetime import UTC, datetime, timedelta, timezone
from typing import Any, Literal

import psycopg
import pytest

from hauntops_worker.detection import (
    SOURCE,
    Decision,
    LatestAutoIncident,
    LinkOpen,
    LinkResolved,
    Open,
    decide,
    pattern,
    window_start,
)

from .conftest import (
    burst_records,
    detection_limits,
    detection_rows,
    incident_events_for,
    incidents_for,
    insert_logs,
    one,
    run_detection_until_idle,
    seed_detection,
    seed_project,
)

SEED = 20261208
CASES = 2_000

type Kind = Literal["none", "open", "investigating", "resolved", "reopened", "resolved_no_time"]
type Offset = Literal["before", "equal", "after"]

KINDS: tuple[Kind, ...] = ("none", "open", "investigating", "resolved", "reopened", "resolved_no_time")
OFFSETS: tuple[Offset, ...] = ("before", "equal", "after")
BASE = datetime(2026, 1, 1, tzinfo=UTC)


# ---------------------------------------------------------------------------------------------------------------------
# Generator and oracle.
# ---------------------------------------------------------------------------------------------------------------------


def _instant(rng: random.Random) -> datetime:
    """A random instant in 2026 at microsecond precision, in UTC or a random fixed offset (same instant either way)."""
    at = BASE + timedelta(seconds=rng.randrange(365 * 86_400), microseconds=rng.randrange(1_000_000))
    if rng.random() < 0.5:
        return at
    return at.astimezone(timezone(timedelta(minutes=rng.randrange(-12 * 60, 14 * 60 + 1, 15))))


def _delta(rng: random.Random) -> timedelta:
    """A strictly positive distance: 1 microsecond (the boundary), up to a minute, or up to two days."""
    match rng.randrange(3):
        case 0:
            return timedelta(microseconds=1)
        case 1:
            return timedelta(microseconds=rng.randrange(1, 60_000_001))
        case _:
            return timedelta(seconds=rng.randrange(1, 2 * 86_400), microseconds=rng.randrange(1_000_000))


def _case(rng: random.Random) -> tuple[Kind, Offset, datetime, LatestAutoIncident | None, timedelta]:
    kind = rng.choice(KINDS)
    offset = rng.choice(OFFSETS)
    cooldown = timedelta(minutes=rng.choice((0, 1, 30, 1440, rng.randrange(0, 1441))))
    resolved_at = _instant(rng)
    shift = {"before": -_delta(rng), "equal": timedelta(0), "after": _delta(rng)}[offset]
    window = resolved_at + cooldown + shift
    incident_id = uuid.UUID(int=rng.getrandbits(128))
    latest: LatestAutoIncident | None
    match kind:
        case "none":
            latest = None
        case "open":
            latest = LatestAutoIncident(id=incident_id, status="Open", resolved_at=None)
        case "investigating":
            latest = LatestAutoIncident(id=incident_id, status="Investigating",
                                        resolved_at=resolved_at if rng.random() < 0.3 else None)
        case "resolved":
            latest = LatestAutoIncident(id=incident_id, status="Resolved", resolved_at=resolved_at)
        case "reopened":  # a person reopened it; a stale resolution time may still be stored
            latest = LatestAutoIncident(id=incident_id, status="Open",
                                        resolved_at=resolved_at if rng.random() < 0.7 else None)
        case "resolved_no_time":
            latest = LatestAutoIncident(id=incident_id, status="Resolved", resolved_at=None)
    return kind, offset, window, latest, cooldown


def _expected(kind: Kind, offset: Offset, latest: LatestAutoIncident | None) -> Decision:
    """The requirement table, written independently of `decide`."""
    if latest is None or kind == "resolved_no_time":
        return Open()
    if kind in ("open", "investigating", "reopened"):
        return LinkOpen(incident_id=latest.id)
    return LinkResolved(incident_id=latest.id) if offset == "before" else Open()


# ---------------------------------------------------------------------------------------------------------------------
# Property 8 (pure function).
# ---------------------------------------------------------------------------------------------------------------------


def test_decide_matches_the_requirement_table_for_seeded_states() -> None:
    """**Validates: Requirements 4.1, 5.1, 5.3, 5.4, 5.5**"""
    rng = random.Random(SEED)
    seen: set[tuple[Kind, Offset]] = set()
    for i in range(CASES):
        kind, offset, window, latest, cooldown = _case(rng)
        seen.add((kind, offset))
        snapshot = latest.model_copy() if latest is not None else None
        got = decide(window, latest, cooldown)
        context = f"case {i} (seed {SEED}): kind={kind} offset={offset} window={window} latest={latest} cooldown={cooldown}"
        assert got == _expected(kind, offset, latest), context
        assert decide(window, latest, cooldown) == got, f"not deterministic: {context}"
        assert latest == snapshot, f"input changed: {context}"
        # The result depends on the instant only: the same window in another offset decides the same way.
        assert decide(window.astimezone(UTC), latest, cooldown) == got, f"offset-dependent: {context}"
    assert seen == {(k, o) for k in KINDS for o in OFFSETS}, "generator missed a combination"


@pytest.mark.parametrize(
    ("status", "resolved_at", "window", "cooldown_minutes", "expected"),
    [
        ("Open", None, datetime(2026, 1, 1, 9, 0, tzinfo=UTC), 30, "LinkedOpen"),
        ("Investigating", None, datetime(2026, 1, 1, 9, 0, tzinfo=UTC), 30, "LinkedOpen"),
        ("Open", datetime(2026, 1, 1, 8, 0, tzinfo=UTC), datetime(2026, 1, 2, tzinfo=UTC), 0, "LinkedOpen"),  # reopened
        ("Resolved", datetime(2026, 1, 1, 10, 0, tzinfo=UTC), datetime(2026, 1, 1, 10, 25, tzinfo=UTC), 30,
         "LinkedResolved"),
        ("Resolved", datetime(2026, 1, 1, 10, 0, tzinfo=UTC), datetime(2026, 1, 1, 9, 55, tzinfo=UTC), 30,
         "LinkedResolved"),  # a look-back burst from before the resolution
        ("Resolved", datetime(2026, 1, 1, 10, 0, tzinfo=UTC), datetime(2026, 1, 1, 10, 30, tzinfo=UTC), 30, "Opened"),
        ("Resolved", datetime(2026, 1, 1, 10, 0, tzinfo=UTC), datetime(2026, 1, 1, 10, 35, tzinfo=UTC), 30, "Opened"),
        ("Resolved", datetime(2026, 1, 1, 10, 0, tzinfo=UTC), datetime(2026, 1, 1, 10, 0, tzinfo=UTC), 0, "Opened"),
        ("Resolved", None, datetime(2026, 1, 1, 10, 0, tzinfo=UTC), 1440, "Opened"),
    ],
)
def test_decide_boundaries(status: Any, resolved_at: datetime | None, window: datetime, cooldown_minutes: int,
                           expected: str) -> None:
    incident_id = uuid.uuid4()
    latest = LatestAutoIncident(id=incident_id, status=status, resolved_at=resolved_at)
    got = decide(window, latest, timedelta(minutes=cooldown_minutes))
    assert got.outcome == expected
    if not isinstance(got, Open):
        assert got.incident_id == incident_id


def test_decide_without_an_auto_incident_opens() -> None:
    assert decide(BASE, None, timedelta(minutes=30)) == Open()


# ---------------------------------------------------------------------------------------------------------------------
# Property 8 (database): manual and webhook incidents are never matched.
# ---------------------------------------------------------------------------------------------------------------------


@pytest.mark.parametrize("source", ["manual", "webhook", "webhook:grafana"])
def test_burst_never_links_to_a_manual_or_webhook_incident_with_the_same_text(
        conn: psycopg.Connection[dict[str, Any]], source: str) -> None:
    """**Validates: Requirements 4.1, 5.6**"""
    service, message = "payments", "Payment gateway timeout after 5000ms (test data)"
    project_id = seed_project(conn, services=(service,))
    service_id = one(conn, "SELECT id FROM project_services WHERE project_id = %s AND name = %s",
                     project_id, service)["id"]
    start = window_start(datetime.now(UTC) - timedelta(hours=2), 5)
    message_pattern = pattern(message)

    # An Open incident of the other source with the same service and text as the burst. A detection record of the
    # same group (an earlier window) points to it, so only the source rule keeps the detector from matching it.
    other_id = uuid.uuid4()
    with conn.transaction(), conn.cursor() as cur:
        cur.execute(
            """INSERT INTO incidents (id, project_id, service_id, title, description, severity, status, source, origin,
                                      occurred_at, created_at)
               VALUES (%s, %s, %s, %s, %s, 'High', 'Open', %s, 'Demo', %s, now())""",
            (other_id, project_id, service_id, f"{service}: {message_pattern}", message, source, start),
        )
        earlier = start - timedelta(hours=1)
        cur.execute(
            """INSERT INTO detection_records (id, project_id, incident_id, service, message_pattern, window_start,
                   window_end, window_minutes, threshold, record_count, highest_level, first_logged_at, last_logged_at,
                   outcome, from_look_back, origin, created_at)
               VALUES (%s, %s, %s, %s, %s, %s, %s, 5, 10, 10, 'Error', %s, %s, 'LinkedOpen', false, 'Demo', now())""",
            (uuid.uuid4(), project_id, other_id, service, message_pattern, earlier, earlier + timedelta(minutes=5),
             earlier, earlier + timedelta(seconds=9)),
        )

    insert_logs(conn, project_id, burst_records(service, message, start, 10))
    seed_detection(conn, project_id, threshold=10, window_minutes=5, look_back_hours=24, cooldown_minutes=30)
    results = run_detection_until_idle(conn, project_id, limits=detection_limits())

    assert results and results[-1].status == "completed"
    assert sum(r.incidents_opened for r in results) == 1
    assert sum(r.bursts_linked for r in results) == 0

    auto = incidents_for(conn, project_id, source=SOURCE)
    assert len(auto) == 1 and auto[0]["status"] == "Open"
    burst_row = next(r for r in detection_rows(conn, project_id) if r["window_start"] == start)
    assert burst_row["outcome"] == "Opened"
    assert burst_row["incident_id"] == auto[0]["id"]

    other = one(conn, "SELECT * FROM incidents WHERE project_id = %s AND id = %s", project_id, other_id)
    assert (other["status"], other["source"], other["title"], other["description"]) == (
        "Open", source, f"{service}: {message_pattern}", message)
    assert incident_events_for(conn, other_id) == []
