"""
Property 12: origin is honest and consistent.

An Auto_Incident is Live only when its project is Live and every record of the opening burst is Live; otherwise it
is Demo. Its detection records and events carry that same origin: a burst linked to an existing incident takes the
incident's origin, and a burst not opened because of the per-cycle limit takes the rule's result for its own records.

`incident_origin`, `Burst.all_live` and `build_incident` are checked against an independent oracle over seeded
random project origins and record origin mixes (Live, Demo, Recorded). Database cases run whole detection cycles over
seeded projects and check every incident, detection record and event against the oracle. All data is test data in
throwaway projects.

**Validates: Requirements 8.1, 8.2, 8.4**
"""

from __future__ import annotations

import random
import uuid
from datetime import UTC, datetime, timedelta
from typing import Any, Literal

import psycopg

from hauntops_worker.db import Origin
from hauntops_worker.detection import (
    SOURCE,
    Burst,
    BurstRecord,
    DetectionSettings,
    build_incident,
    incident_origin,
    window_start,
)

from .conftest import (
    _all,
    detection_limits,
    detection_rows,
    incident_events_for,
    incidents_for,
    insert_logs,
    run_detection_until_idle,
    seed_detection,
    seed_project,
)

SEED = 20261213
PURE_CASES = 2_000
DB_CASES = 16
WINDOW_MINUTES = 5

type ProjectOrigin = Literal["Live", "Demo"]
type Mix = Literal["all_live", "all_demo", "one_other", "random"]

PROJECT_ORIGINS: tuple[ProjectOrigin, ...] = ("Live", "Demo")
RECORD_ORIGINS: tuple[Origin, ...] = ("Live", "Demo", "Recorded")
MIXES: tuple[Mix, ...] = ("all_live", "all_demo", "one_other", "random")
SERVICES: tuple[str, ...] = ("orders", "payments", "search")
MESSAGES: tuple[str, ...] = (
    "Payment gateway timeout after 5000ms (test data)",
    "Order 4411 failed: inventory reservation rejected (test data)",
    "Search index unavailable, retry 3 of 3 (test data)",
)


# ---------------------------------------------------------------------------------------------------------------------
# Oracle and generators.
# ---------------------------------------------------------------------------------------------------------------------


def _expected_origin(project_origin: str, record_origins: list[str]) -> str:
    """Requirements 8.1 and 8.2, written independently of `incident_origin`."""
    if project_origin != "Live":
        return "Demo"
    for origin in record_origins:
        if origin != "Live":
            return "Demo"
    return "Live"


def _origins(rng: random.Random, mix: Mix, count: int) -> list[Origin]:
    """`count` record origins following the mix. "one_other" is all Live except one Demo or Recorded record."""
    match mix:
        case "all_live":
            return ["Live"] * count
        case "all_demo":
            return [rng.choice(("Demo", "Recorded")) for _ in range(count)]
        case "one_other":
            origins: list[Origin] = ["Live"] * count
            origins[rng.randrange(count)] = rng.choice(("Demo", "Recorded"))
            return origins
        case "random":
            return [rng.choice(("Live", "Live", *RECORD_ORIGINS)) for _ in range(count)]


# ---------------------------------------------------------------------------------------------------------------------
# Property 12 (pure functions).
# ---------------------------------------------------------------------------------------------------------------------


def test_incident_origin_matches_the_rule_for_seeded_mixes() -> None:
    """**Validates: Requirements 8.1, 8.2**"""
    rng = random.Random(SEED)
    start = window_start(datetime(2026, 3, 1, 12, 0, tzinfo=UTC), WINDOW_MINUTES)
    seen: set[tuple[str, str]] = set()
    for i in range(PURE_CASES):
        project_origin = rng.choice(PROJECT_ORIGINS)
        mix = rng.choice(MIXES)
        count = rng.randint(2, 20)
        origins = _origins(rng, mix, count)
        # Records in a shuffled order: the rule must not depend on which record comes first.
        records = [BurstRecord(id=uuid.UUID(int=rng.getrandbits(128)),
                               logged_at=start + timedelta(seconds=rng.randrange(WINDOW_MINUTES * 60)),
                               level=rng.choice(("Error", "error", "Fatal")), message=MESSAGES[0], origin=origin)
                   for origin in origins]
        rng.shuffle(records)
        burst = Burst.from_records("payments", start, WINDOW_MINUTES, records)
        expected = _expected_origin(project_origin, origins)
        context = f"case {i} (seed {SEED}): project={project_origin} mix={mix} origins={origins}"

        assert burst.all_live == all(o == "Live" for o in origins), context
        assert incident_origin(project_origin, burst.all_live) == expected, context
        draft = build_incident(burst, DetectionSettings(enabled=True, threshold=count, window_minutes=WINDOW_MINUTES),
                               {}, start + timedelta(minutes=WINDOW_MINUTES), False,
                               project_id=uuid.UUID(int=rng.getrandbits(128)), project_origin=project_origin)
        assert draft.origin == expected, context
        seen.add((project_origin, expected))
    # Only a Live project with all-Live records is Live; every other combination is Demo.
    assert seen == {("Live", "Live"), ("Live", "Demo"), ("Demo", "Demo")}, "generator missed a combination"


def test_incident_origin_truth_table() -> None:
    """**Validates: Requirements 8.1, 8.2**"""
    assert incident_origin("Live", True) == "Live"
    assert incident_origin("Live", False) == "Demo"
    assert incident_origin("Demo", True) == "Demo"
    assert incident_origin("Demo", False) == "Demo"
    assert incident_origin("Recorded", True) == "Demo"  # anything other than a Live project is not live evidence


# ---------------------------------------------------------------------------------------------------------------------
# Property 12 (database): incidents, detection records and events of whole detection cycles.
# ---------------------------------------------------------------------------------------------------------------------


def _assert_origins(conn: psycopg.Connection[dict[str, Any]], project_id: uuid.UUID, project_origin: str,
                    context: str) -> set[str]:
    """
    Check every detection record, Auto_Incident and event of the project against the rule. Returns the categories
    seen: "opened:<origin>", "linked", "linked_rule_differs" (the burst alone would get the other origin) and
    "limited".
    """
    log_origin = {r["id"]: r["origin"]
                  for r in _all(conn, "SELECT id, origin FROM log_records WHERE project_id = %s", project_id)}
    incidents = {i["id"]: i for i in incidents_for(conn, project_id, source=SOURCE)}
    rows = detection_rows(conn, project_id)
    seen: set[str] = set()
    records_of: dict[uuid.UUID, int] = {}
    opened_by: dict[uuid.UUID, int] = {}

    for row in rows:
        where = f"{context} record {row['service']}@{row['window_start']} ({row['outcome']})"
        origins = [log_origin[i] for i in row["log_record_ids"]]
        assert len(origins) == row["record_count"], where
        rule = _expected_origin(project_origin, origins)
        match row["outcome"]:
            case "Opened":
                incident = incidents[row["incident_id"]]
                assert row["origin"] == rule, where
                assert incident["origin"] == rule, where
                opened_by[incident["id"]] = opened_by.get(incident["id"], 0) + 1
                seen.add(f"opened:{rule}")
            case "LinkedOpen" | "LinkedResolved":
                incident = incidents[row["incident_id"]]
                assert row["origin"] == incident["origin"], where
                seen.add("linked")
                if rule != incident["origin"]:
                    seen.add("linked_rule_differs")
            case "NotOpenedLimit":
                assert row["incident_id"] is None, where
                assert row["origin"] == rule, where
                seen.add("limited")
            case other:
                raise AssertionError(f"{where}: unexpected outcome {other!r}")
        if row["incident_id"] is not None:
            records_of[row["incident_id"]] = records_of.get(row["incident_id"], 0) + 1

    for incident_id, incident in incidents.items():
        where = f"{context} incident {incident_id}"
        assert opened_by.get(incident_id) == 1, f"{where}: not opened by exactly one burst"
        assert incident["origin"] in ("Live", "Demo"), where
        if project_origin != "Live":
            assert incident["origin"] == "Demo", where
        events = incident_events_for(conn, incident_id)
        assert len(events) == records_of[incident_id], f"{where}: one event per opened or linked burst"
        for event in events:
            assert event["type"] in ("incident.created", "incident.detection_linked"), where
            assert event["origin"] == incident["origin"], f"{where}: event {event['type']} origin {event['origin']}"
    return seen


def test_origins_of_seeded_detection_runs_follow_the_rule(conn: psycopg.Connection[dict[str, Any]]) -> None:
    """
    Seeded projects (Live and Demo) with one to three groups, each with bursts in one to three windows and a record
    origin mix per window. By construction the first group's first window is the earliest burst (so it opens), its
    second window links to that incident with an origin mix chosen so that the burst alone would often get the
    other origin, and every third case has a per-cycle open limit of 1 with a second group (so a burst is limited).

    **Validates: Requirements 8.1, 8.2, 8.4**
    """
    rng = random.Random(SEED + 1)
    base = window_start(datetime.now(UTC) - timedelta(hours=6), WINDOW_MINUTES)
    seen: set[str] = set()
    for i in range(DB_CASES):
        project_origin = PROJECT_ORIGINS[i % 2]
        first_mix = MIXES[(i // 2) % len(MIXES)]
        limit = 1 if i % 3 == 0 else rng.choice((1, 2, 10))
        group_count = rng.randint(2, 3) if i % 3 == 0 else rng.randint(1, 3)
        threshold = rng.randint(2, 5)
        services = rng.sample(SERVICES, group_count)
        project_id = seed_project(conn, origin=project_origin, services=tuple(rng.sample(SERVICES, rng.randint(0, 3))),
                                  name=f"origin test project {i} (test data)")

        records: list[dict[str, Any]] = []
        windows = 0
        for g, service in enumerate(services):
            if g == 0:
                slots = [0, 1, *([2] if rng.random() < 0.5 else [])]
                # The linked window gets the opposite mix where possible, so its own rule differs from the incident.
                mixes: list[Mix] = [first_mix, "one_other" if first_mix == "all_live" else "all_live"]
                mixes += [rng.choice(MIXES) for _ in slots[2:]]
            else:
                slots = sorted(rng.sample(range(1, 6), rng.randint(1, 3)))
                mixes = [rng.choice(MIXES) for _ in slots]
            message = rng.choice(MESSAGES)
            for slot, mix in zip(slots, mixes, strict=True):
                start = base + timedelta(minutes=2 * WINDOW_MINUTES * slot)
                count = threshold + rng.randint(0, 3)
                for k, origin in enumerate(_origins(rng, mix, count)):
                    records.append({"at": start + timedelta(seconds=k + 1), "service": service, "message": message,
                                    "level": rng.choice(("Error", "Fatal")), "origin": origin})
                windows += 1
        rng.shuffle(records)  # ingestion order must not matter
        insert_logs(conn, project_id, records)
        seed_detection(conn, project_id, threshold=threshold, window_minutes=WINDOW_MINUTES, look_back_hours=24,
                       cooldown_minutes=30)
        results = run_detection_until_idle(conn, project_id, limits=detection_limits(max_new_incidents=limit))

        context = (f"case {i} (seed {SEED + 1}): project={project_origin} first_mix={first_mix} limit={limit} "
                   f"groups={services} threshold={threshold}")
        assert results and results[-1].status == "completed", context
        assert len(detection_rows(conn, project_id)) == windows, f"{context}: one detection record per burst"
        seen |= _assert_origins(conn, project_id, project_origin, context)

    assert {"opened:Live", "opened:Demo", "linked", "linked_rule_differs", "limited"} <= seen, seen


def test_linked_bursts_take_the_incident_origin_in_both_directions(conn: psycopg.Connection[dict[str, Any]]) -> None:
    """
    In a Live project: a Live incident keeps Live on a later burst that has a Recorded record, and a Demo incident
    (opened by a burst with a Demo record) keeps Demo on a later all-Live burst. A third group whose burst is limited
    stores the rule's result for its own records.

    **Validates: Requirements 8.1, 8.2, 8.4**
    """
    project_id = seed_project(conn, origin="Live", name="origin link project (test data)")
    base = window_start(datetime.now(UTC) - timedelta(hours=3), WINDOW_MINUTES)
    later = base + timedelta(minutes=4 * WINDOW_MINUTES)
    orders, payments, search = MESSAGES[1], MESSAGES[0], MESSAGES[2]

    def burst(service: str, message: str, start: datetime, origins: list[Origin]) -> list[dict[str, Any]]:
        return [{"at": start + timedelta(seconds=k), "service": service, "message": message, "origin": o}
                for k, o in enumerate(origins)]

    records = (burst("orders", orders, base, ["Live"] * 3)
               + burst("orders", orders, later, ["Live", "Recorded", "Live"])
               + burst("payments", payments, base, ["Live", "Demo", "Live"])
               + burst("payments", payments, later, ["Live"] * 3)
               + burst("search", search, later, ["Live"] * 3))
    insert_logs(conn, project_id, records)
    seed_detection(conn, project_id, threshold=3, window_minutes=WINDOW_MINUTES, look_back_hours=24)
    # Units run in (window start, service) order: orders and payments open at `base`, so the limit of 2 is reached
    # before `later`, where orders and payments link and search is limited.
    results = run_detection_until_idle(conn, project_id, limits=detection_limits(max_new_incidents=2))
    assert results and results[-1].status == "completed"

    rows = {(r["service"], r["window_start"]): r for r in detection_rows(conn, project_id)}
    incidents = {i["id"]: i for i in incidents_for(conn, project_id, source=SOURCE)}
    assert len(rows) == 5 and len(incidents) == 2

    orders_open, orders_link = rows[("orders", base)], rows[("orders", later)]
    payments_open, payments_link = rows[("payments", base)], rows[("payments", later)]
    limited = rows[("search", later)]
    assert (orders_open["outcome"], orders_open["origin"], incidents[orders_open["incident_id"]]["origin"]) == (
        "Opened", "Live", "Live")
    assert (orders_link["outcome"], orders_link["origin"], orders_link["incident_id"]) == (
        "LinkedOpen", "Live", orders_open["incident_id"])
    assert (payments_open["outcome"], payments_open["origin"], incidents[payments_open["incident_id"]]["origin"]) == (
        "Opened", "Demo", "Demo")
    assert (payments_link["outcome"], payments_link["origin"], payments_link["incident_id"]) == (
        "LinkedOpen", "Demo", payments_open["incident_id"])
    assert (limited["outcome"], limited["origin"], limited["incident_id"]) == ("NotOpenedLimit", "Live", None)

    for incident_id, expected in ((orders_open["incident_id"], "Live"), (payments_open["incident_id"], "Demo")):
        events = incident_events_for(conn, incident_id)
        assert [e["type"] for e in events] == ["incident.created", "incident.detection_linked"]
        assert [e["origin"] for e in events] == [expected, expected]
    _assert_origins(conn, project_id, "Live", "link case")


def test_demo_project_is_demo_even_when_every_record_is_live(conn: psycopg.Connection[dict[str, Any]]) -> None:
    """**Validates: Requirements 8.1, 8.4**"""
    project_id = seed_project(conn, origin="Demo", name="origin demo project (test data)")
    start = window_start(datetime.now(UTC) - timedelta(hours=2), WINDOW_MINUTES)
    insert_logs(conn, project_id, [{"at": start + timedelta(seconds=k), "service": "orders", "message": MESSAGES[1]}
                                   for k in range(4)], origin="Live")
    seed_detection(conn, project_id, threshold=4, window_minutes=WINDOW_MINUTES, look_back_hours=24)
    results = run_detection_until_idle(conn, project_id, limits=detection_limits())
    assert results and results[-1].status == "completed"

    [incident] = incidents_for(conn, project_id, source=SOURCE)
    [row] = detection_rows(conn, project_id)
    assert (incident["origin"], row["origin"], row["outcome"]) == ("Demo", "Demo", "Opened")
    assert [e["origin"] for e in incident_events_for(conn, incident["id"])] == ["Demo"]
