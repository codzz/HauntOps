"""
Property 9: linking preserves the incident and records an event.
Seeded random cases (random.Random, no hypothesis) open one Auto_Incident from a look-back or live burst, let a
person move it to Open, Investigating, Resolved (within the cooldown) or reopened and optionally edit it, then
feed one to three later bursts of the same group through `run_cycle`. After every link the incident row is
byte-equal to the snapshot taken before it, and exactly one `incident.detection_linked` event with exactly one
outbox row exists for the new detection record, written in the same transaction as that record.
All data is test data in throwaway projects.
**Validates: Requirements 5.2, 13.2**
"""

from __future__ import annotations

import random
from datetime import UTC, datetime, timedelta
from typing import Any, Literal

import psycopg

from hauntops_worker.detection import SOURCE, pattern, window_start

from .conftest import (
    detection_limits,
    detection_rows,
    incident_events_for,
    incidents_for,
    insert_logs,
    run_detection_until_idle,
    seed_detection,
    seed_project,
)

SEED = 20261210
CASES = 12
COOLDOWN_MINUTES = 30

type Kind = Literal["open", "investigating", "resolved", "reopened"]

KINDS: tuple[Kind, ...] = ("open", "investigating", "resolved", "reopened")
LEVELS = ("Warn", "Error", "Fatal")
SERVICES = ("payments", "orders", "inventory")
TEMPLATES = (
    "Payment gateway timeout after {a}ms for order {b} (test data)",
    "Database connection pool exhausted: {a} of {b} connections busy (test data)",
    "Inventory reservation {a} failed with status {b} (test data)",
)
PRESERVED = ("title", "description", "severity", "status", "occurred_at")


def _records(rng: random.Random, service: str, template: str, start: datetime, window_minutes: int, count: int,
             origin: str) -> list[dict[str, Any]]:
    """`count` records of one group inside [start, start + window), with random levels and numbers in the text."""
    return [
        {"at": start + timedelta(seconds=rng.randrange(window_minutes * 60), microseconds=rng.randrange(1_000_000)),
         "service": service, "level": rng.choice(LEVELS), "origin": origin,
         "message": template.format(a=rng.randrange(1, 100_000), b=rng.randrange(1, 10_000))}
        for _ in range(count)
    ]


def _edit_as_a_person(conn: psycopg.Connection[dict[str, Any]], rng: random.Random, incident: dict[str, Any],
                      kind: Kind, last_window: datetime) -> None:
    """Change status (and sometimes title and severity) the way the API's incident endpoints would."""
    status, resolved_at = "Open", None
    match kind:
        case "investigating":
            status = "Investigating"
        case "resolved":  # every later window starts before resolved_at + cooldown, so the bursts link
            status = "Resolved"
            resolved_at = last_window + timedelta(minutes=rng.randrange(-(COOLDOWN_MINUTES - 1), 60))
        case "reopened":  # a stale resolution time stays stored after reopening
            resolved_at = incident["created_at"] - timedelta(hours=rng.randrange(1, 48))
        case "open":
            pass
    title, severity = incident["title"], incident["severity"]
    if rng.random() < 0.5:
        title = f"{title[:270]} (edited by a person)"
        severity = rng.choice(("Low", "Medium", "High", "Critical"))
    with conn.transaction(), conn.cursor() as cur:
        cur.execute(
            "UPDATE incidents SET status = %s, resolved_at = %s, title = %s, severity = %s WHERE project_id = %s AND id = %s",
            (status, resolved_at, title, severity, incident["project_id"], incident["id"]),
        )


def _as_bytes(row: dict[str, Any]) -> dict[str, bytes]:
    """The preserved fields as bytes: text as UTF-8, the start time as its exact UTC ISO form."""
    return {k: (row[k].astimezone(UTC).isoformat() if isinstance(row[k], datetime) else str(row[k])).encode("utf-8")
            for k in PRESERVED}


def test_linking_preserves_the_incident_and_records_one_event(conn: psycopg.Connection[dict[str, Any]]) -> None:
    """**Validates: Requirements 5.2, 13.2**"""
    rng = random.Random(SEED)
    seen: set[Kind] = set()
    for case in range(CASES):
        kind = KINDS[case % len(KINDS)]
        seen.add(kind)
        service, template = rng.choice(SERVICES), rng.choice(TEMPLATES)
        window_minutes = rng.choice((1, 5, 15))
        threshold = rng.randint(3, 12)
        project_origin = rng.choice(("Live", "Demo"))
        record_origin = project_origin if rng.random() < 0.8 else "Demo"
        first_from_look_back = rng.random() < 0.5
        first_window = window_start(datetime.now(UTC) - timedelta(hours=12), window_minutes)
        later_windows = [first_window + timedelta(minutes=window_minutes * k)
                         for k in sorted(rng.sample(range(1, 40), rng.randint(1, 3)))]
        expected_outcome = "LinkedResolved" if kind == "resolved" else "LinkedOpen"
        context = (f"case {case} (seed {SEED}): kind={kind} service={service} window={window_minutes}m "
                   f"threshold={threshold} look_back_first={first_from_look_back} windows={later_windows}")

        project_id = seed_project(conn, origin=project_origin, services=(service,), name=f"linking case {case}")
        first = _records(rng, service, template, first_window, window_minutes,
                         rng.randint(threshold, threshold + 5), record_origin)
        settings = {"minimum_level": "Warn", "threshold": threshold, "window_minutes": window_minutes,
                    "look_back_hours": 24, "cooldown_minutes": COOLDOWN_MINUTES}
        if first_from_look_back:
            insert_logs(conn, project_id, first)
            seed_detection(conn, project_id, **settings)
        else:
            seed_detection(conn, project_id, **settings)
            insert_logs(conn, project_id, first)
        results = run_detection_until_idle(conn, project_id, limits=detection_limits())
        assert results and results[-1].status == "completed", context
        opened = incidents_for(conn, project_id, source=SOURCE)
        assert len(opened) == 1, context

        _edit_as_a_person(conn, rng, opened[0], kind, later_windows[-1])
        snapshot = incidents_for(conn, project_id, source=SOURCE)[0]
        incident_id = snapshot["id"]
        snapshot_bytes = _as_bytes(snapshot)

        for window in later_windows:
            link_context = f"{context} link window={window}"
            rows_before = {r["id"] for r in detection_rows(conn, project_id)}
            events_before = incident_events_for(conn, incident_id)
            count = rng.randint(threshold, threshold + 8)
            ids = insert_logs(conn, project_id,
                              _records(rng, service, template, window, window_minutes, count, record_origin))

            results = run_detection_until_idle(conn, project_id, limits=detection_limits())
            assert results and results[-1].status == "completed", link_context
            assert sum(r.incidents_opened for r in results) == 0, link_context
            assert sum(r.bursts_linked for r in results) == 1, link_context

            # The incident is untouched: the whole row, and the preserved fields byte for byte.
            incidents = incidents_for(conn, project_id)
            assert [i["id"] for i in incidents] == [incident_id], link_context
            assert incidents[0] == snapshot, link_context
            assert _as_bytes(incidents[0]) == snapshot_bytes, link_context

            new_rows = [r for r in detection_rows(conn, project_id) if r["id"] not in rows_before]
            assert len(new_rows) == 1, link_context
            record = new_rows[0]
            assert (record["window_start"], record["service"], record["message_pattern"]) == (
                window, service, pattern(template.format(a=1, b=1))), link_context
            assert (record["outcome"], record["incident_id"], record["record_count"]) == (
                expected_outcome, incident_id, count), link_context
            assert record["log_record_ids"] == sorted(ids), link_context

            # Earlier events are unchanged and exactly one event was added, for this detection record.
            events_after = incident_events_for(conn, incident_id)
            assert [(e["id"], e["type"], e["payload"]) for e in events_after[:len(events_before)]] == [
                (e["id"], e["type"], e["payload"]) for e in events_before], link_context
            added = events_after[len(events_before):]
            assert len(added) == 1, link_context
            event = added[0]
            assert event["type"] == "incident.detection_linked", link_context
            assert event["outbox_count"] == 1, link_context
            assert (event["project_id"], event["investigation_id"], event["origin"]) == (
                project_id, None, snapshot["origin"]), link_context
            assert event["created_at"] == record["created_at"], f"not one transaction: {link_context}"
            payload = event["payload"]
            assert payload["detectionRecordId"] == str(record["id"]), link_context
            assert (payload["outcome"], payload["recordCount"]) == (expected_outcome, count), link_context
            assert datetime.fromisoformat(payload["window"]["start"]) == window, link_context
            assert payload["window"]["minutes"] == window_minutes, link_context

            linked_for_record = [e for e in events_after if e["type"] == "incident.detection_linked"
                                 and e["payload"].get("detectionRecordId") == str(record["id"])]
            assert len(linked_for_record) == 1, link_context

    assert seen == set(KINDS), "generator missed an incident state"
