"""
Properties 13 and 14 (task 4.14): detection starts no investigation, and opening an incident persists one
`incident.created` event with the right payload, through the outbox, carrying no raw log message text.

A seeded random.Random builds rounds over a few services and message sources: the fingerprint vectors of
testdata/detection-vectors.json (secret-bearing ones included) and templates with variable numbers and quoted values,
so no raw message is contained in its Message_Pattern. Each round stores its records in a fresh project as look-back
records (stored before enabling), as two live ingestion batches, or both. Phases never share a window, and the first
group's first window of every phase is a burst. Before the second live batch the project's incidents are resolved, so
its bursts link to a resolved incident. A queued investigation and job in another project are the baseline that no
cycle may change. All data is test data in throwaway projects.

**Validates: Requirements 9.1, 13.1, 13.3, 13.4**
"""

from __future__ import annotations

import json
import random
import uuid
from collections.abc import Iterator
from dataclasses import dataclass
from datetime import UTC, datetime, timedelta
from typing import Any

import jsonschema
import psycopg

from hauntops_worker.detection import CycleResult, pattern, window_start
from tests.conftest import (
    CONTRACTS,
    REPO,
    _all,
    burst_records,
    detection_limits,
    detection_rows,
    incident_events_for,
    incidents_for,
    insert_logs,
    one,
    run_detection_until_idle,
    seed_detection,
    seed_job,
    seed_project,
)

SEED = 414
ROUNDS = 6
MODES = ("live", "look-back", "both")
SERVICES = ("orders", "payments", "checkout-api")
TEMPLATES = (
    "Payment gateway timeout after {n} ms",
    "Inventory reservation failed for order {n}",
    'Upstream "{word}" returned 503 for request {n}',
)
WORDS = ("alpha", "beta", "gamma")
MATCHING = ("Error", "Error", "Fatal")  # every round uses minimum level Error
BELOW_MINIMUM = ("Debug", "Info", "Warn")
SECRETS = ("hunter2", "test-token-not-real", "test-password")  # the fake secrets inside the secret-* vectors

CREATED_SCHEMA = json.loads((CONTRACTS / "detection-created-event.schema.json").read_text(encoding="utf-8"))
VALIDATOR = jsonschema.Draft202012Validator(CREATED_SCHEMA,
                                            format_checker=jsonschema.Draft202012Validator.FORMAT_CHECKER)

# Fingerprint vectors whose raw message differs from its Message_Pattern: raw input -> expected pattern.
VECTORS: dict[str, str] = {
    v["input"]: v["expected"]
    for v in json.loads((REPO / "testdata" / "detection-vectors.json").read_text(encoding="utf-8"))["fingerprint"]
    if v["input"].strip() and v["input"] != v["expected"]
}

type Source = tuple[str, str]  # ("vector", raw message) or ("template", format string)
type Group = tuple[str, Source]  # (service, message source)

SOURCES: tuple[Source, ...] = (*(("vector", m) for m in VECTORS), *(("template", t) for t in TEMPLATES))


@dataclass(frozen=True)
class Scenario:
    mode: str
    origin: str
    threshold: int
    minutes: int
    registered: tuple[str, ...]
    look_back: tuple[dict[str, Any], ...]  # stored before enabling
    live: tuple[tuple[dict[str, Any], ...], ...]  # ingestion batches after enabling


def _message(rng: random.Random, source: Source) -> str:
    kind, text = source
    return text if kind == "vector" else text.format(n=rng.randint(1, 99_999), word=rng.choice(WORDS))


def _phase(rng: random.Random, groups: list[Group], starts: list[datetime], threshold: int,
           minutes: int) -> list[dict[str, Any]]:
    """
    Records of one phase: for each window and group a matching count below, at or above the threshold, plus up to
    two records below the minimum level. The first group's first window is always a burst.
    """
    span_ms = minutes * 60_000
    records: list[dict[str, Any]] = []
    for w, start in enumerate(starts):
        for g, (service, source) in enumerate(groups):
            count = threshold if w == 0 and g == 0 else rng.choice(
                (0, rng.randint(1, threshold - 1), threshold, threshold + rng.randint(1, 3)))
            levels = ([rng.choice(MATCHING) for _ in range(count)]
                      + [rng.choice(BELOW_MINIMUM) for _ in range(rng.randint(0, 2))])
            for level in levels:
                records.append({"at": start + timedelta(milliseconds=rng.randrange(span_ms)), "service": service,
                                "message": _message(rng, source), "level": level})
    records.sort(key=lambda r: r["at"])
    return records


def _scenario(rng: random.Random, base: datetime, mode: str) -> Scenario:
    threshold = rng.randint(2, 5)
    minutes = rng.choice((1, 2, 5))
    services = rng.sample(SERVICES, rng.randint(1, 2))
    sources = rng.sample(SOURCES, rng.randint(1, 3))
    groups: list[Group] = [(s, src) for s in services for src in sources]

    def starts(first_slot: int) -> list[datetime]:
        """Two or three windows among four slots from `first_slot`, so phases never share a window."""
        slots = sorted(rng.sample(range(first_slot, first_slot + 4), rng.randint(2, 3)))
        return [base + timedelta(minutes=minutes * k) for k in slots]

    look_back = _phase(rng, groups, starts(0), threshold, minutes) if mode != "live" else []
    live = [_phase(rng, groups, starts(4 + 4 * b), threshold, minutes) for b in range(2)] if mode != "look-back" else []
    return Scenario(mode=mode, origin=rng.choice(("Demo", "Live")), threshold=threshold, minutes=minutes,
                    registered=tuple(s for s in services if rng.random() < 0.5), look_back=tuple(look_back),
                    live=tuple(tuple(batch) for batch in live))


def _investigation_rows(conn: psycopg.Connection[Any]) -> tuple[list[dict[str, Any]], list[dict[str, Any]]]:
    """Every investigations and investigation_jobs row in the database, by id."""
    return (_all(conn, "SELECT * FROM investigations ORDER BY id"),
            _all(conn, "SELECT * FROM investigation_jobs ORDER BY id"))


def _assert_no_investigation(conn: psycopg.Connection[Any],
                             before: tuple[list[dict[str, Any]], list[dict[str, Any]]], label: str) -> None:
    investigations, jobs = _investigation_rows(conn)
    assert (len(investigations), len(jobs)) == (len(before[0]), len(before[1])), f"{label}: row counts changed"
    assert (investigations, jobs) == before, f"{label}: investigation or job rows changed"


def _drain(conn: psycopg.Connection[Any], project_id: uuid.UUID, label: str) -> list[CycleResult]:
    results = run_detection_until_idle(conn, project_id, limits=detection_limits(), max_cycles=20)
    assert results, f"{label}: the project was not claimed"
    assert all(r.status == "completed" and r.error is None for r in results), f"{label}: {results}"
    assert not results[-1].pending, f"{label}: {results}"
    return results


def _resolve_auto_incidents(conn: psycopg.Connection[Any], project_id: uuid.UUID) -> None:
    """Resolve the project's Auto_Incidents now, the way a person would (test setup)."""
    with conn.transaction(), conn.cursor() as cur:
        cur.execute("UPDATE incidents SET status = 'Resolved', resolved_at = now() "
                    "WHERE project_id = %s AND source = 'auto:logs'", (project_id,))
        assert cur.rowcount >= 1


def _strings(value: Any) -> Iterator[str]:
    """Every string in a JSON value, keys included."""
    if isinstance(value, str):
        yield value
    elif isinstance(value, dict):
        for k, v in value.items():
            yield k
            yield from _strings(v)
    elif isinstance(value, list):
        for v in value:
            yield from _strings(v)


def _assert_no_message_text(payload: Any, messages: set[str], label: str) -> None:
    strings = list(_strings(payload))
    leaked = sorted({m for m in messages for s in strings if m in s})
    assert not leaked, f"{label}: raw log message text in event payload {payload}: {leaked}"
    secrets = sorted({x for x in SECRETS for s in strings if x in s})
    assert not secrets, f"{label}: secret in event payload {payload}: {secrets}"


def _assert_created_event(conn: psycopg.Connection[Any], event: dict[str, Any], incident: dict[str, Any],
                          row: dict[str, Any], logs: dict[uuid.UUID, dict[str, Any]], until: datetime, minutes: int,
                          label: str) -> None:
    """The created event matches the detection record that opened the incident and the stored records it links."""
    payload = event["payload"]
    errors = [e.message for e in VALIDATOR.iter_errors(payload)]
    assert not errors, f"{label}: created payload {payload} violates the contract: {errors}"

    records = [logs[i] for i in row["log_record_ids"]]
    assert records, f"{label}: detection record {row['id']} links no log record"
    look_back = all(r["ingested_at"] < until for r in records)
    assert look_back or all(r["ingested_at"] >= until for r in records), f"{label}: a burst mixes phases"
    start = window_start(min(r["logged_at"] for r in records), minutes)

    assert {k: v for k, v in payload.items() if k != "window"} == {
        "source": "auto:logs", "detectionRecordId": str(row["id"]), "recordCount": len(records),
        "lookBack": look_back, "messagePattern": row["message_pattern"],
    }, label
    window = payload["window"]
    assert set(window) == {"start", "end", "minutes"}, label
    assert (datetime.fromisoformat(window["start"]), datetime.fromisoformat(window["end"]), window["minutes"]) == (
        start, start + timedelta(minutes=minutes), minutes), label
    assert (row["record_count"], row["window_start"], row["from_look_back"]) == (len(records), start, look_back), label
    for r in records:
        assert pattern(r["message"]) == payload["messagePattern"], label
        if r["message"] in VECTORS:
            assert payload["messagePattern"] == VECTORS[r["message"]], label

    assert (event["origin"], event["investigation_id"]) == (incident["origin"], None), label
    # now() is the transaction start time: equal timestamps mean one transaction wrote all of them.
    assert event["created_at"] == incident["created_at"] == row["created_at"], f"{label}: not one transaction"
    outbox = one(conn,
                 """SELECT * FROM outbox_messages
                    WHERE project_id = %s AND type = 'incident_event.persisted' AND payload->>'eventId' = %s""",
                 event["project_id"], str(event["id"]))
    assert outbox["payload"] == {"eventId": str(event["id"])}, label
    assert outbox["created_at"] == event["created_at"], f"{label}: outbox row not written with the event"


def _assert_events(conn: psycopg.Connection[Any], project_id: uuid.UUID, until: datetime, results: list[CycleResult],
                   sc: Scenario, label: str) -> None:
    incidents = incidents_for(conn, project_id)
    rows = detection_rows(conn, project_id)
    opened = {r["incident_id"]: r for r in rows if r["outcome"] == "Opened"}
    assert incidents, f"{label}: nothing was opened"
    assert all(i["source"] == "auto:logs" for i in incidents), label
    assert set(opened) == {i["id"] for i in incidents}, f"{label}: incidents and opening detection records differ"
    assert sum(r.incidents_opened for r in results) == len(incidents), label
    if sc.live:
        assert any(r["outcome"] == "LinkedResolved" for r in rows), f"{label}: no burst linked to a resolved incident"

    logs = {r["id"]: r for r in _all(conn, "SELECT id, message, logged_at, ingested_at FROM log_records "
                                           "WHERE project_id = %s", project_id)}
    messages = {r["message"] for r in logs.values()}
    assert all(m not in pattern(m) for m in messages), f"{label}: a raw message is part of its own pattern"

    event_count = 0
    for incident in incidents:
        events = incident_events_for(conn, incident["id"])
        event_count += len(events)
        assert [e["type"] for e in events][:1] == ["incident.created"], f"{label}: {[e['type'] for e in events]}"
        assert all(e["type"] == "incident.detection_linked" for e in events[1:]), label
        _assert_created_event(conn, events[0], incident, opened[incident["id"]], logs, until, sc.minutes, label)
        for e in events:
            assert (e["project_id"], e["investigation_id"]) == (project_id, None), label
            assert e["outbox_count"] == 1, f"{label}: event {e['id']} has {e['outbox_count']} outbox rows"
            _assert_no_message_text(e["payload"], messages, label)

    assert len(_all(conn, "SELECT id FROM incident_events WHERE project_id = %s", project_id)) == event_count, label
    outbox = _all(conn, "SELECT type, payload FROM outbox_messages WHERE project_id = %s", project_id)
    assert len(outbox) == event_count, f"{label}: {len(outbox)} outbox rows for {event_count} events"
    assert all(o["type"] == "incident_event.persisted" and set(o["payload"]) == {"eventId"} for o in outbox), label


def test_detection_starts_no_investigation_and_each_opened_incident_has_one_created_event_through_the_outbox(
        conn: psycopg.Connection[Any]) -> None:
    rng = random.Random(SEED)
    base = datetime.now(UTC).replace(minute=0, second=0, microsecond=0) - timedelta(hours=3)
    seed_job(conn)  # baseline: a queued investigation and job in another project
    before = _investigation_rows(conn)
    assert (len(before[0]), len(before[1])) == (1, 1)

    for round_no in range(ROUNDS):
        mode = MODES[round_no % len(MODES)]
        sc = _scenario(rng, base, mode)
        label = f"round {round_no} ({mode}, threshold {sc.threshold}, {sc.minutes}-minute windows)"
        project_id = seed_project(conn, origin=sc.origin, services=sc.registered, name=label)
        until = datetime.now(UTC)
        if sc.look_back:
            insert_logs(conn, project_id, [{**r, "ingested_at": until - timedelta(minutes=1)} for r in sc.look_back],
                        origin=sc.origin)
        seed_detection(conn, project_id, threshold=sc.threshold, window_minutes=sc.minutes,
                       look_back_hours=24 if sc.look_back else 0, look_back_until=until)
        _assert_no_investigation(conn, before, f"{label} before the first cycle")
        results = _drain(conn, project_id, label)
        _assert_no_investigation(conn, before, label)

        for b, batch in enumerate(sc.live):
            if b == 1:
                _resolve_auto_incidents(conn, project_id)
            insert_logs(conn, project_id, [{**r, "ingested_at": until + timedelta(seconds=b + 1)} for r in batch],
                        origin=sc.origin)
            results += _drain(conn, project_id, f"{label} live batch {b}")
            _assert_no_investigation(conn, before, f"{label} live batch {b}")

        _assert_events(conn, project_id, until, results, sc, label)


def test_a_secret_bearing_burst_opens_with_one_created_event_carrying_only_the_redacted_pattern(
        conn: psycopg.Connection[Any]) -> None:
    message = 'password="hunter2" rejected for user 42'
    project_id = seed_project(conn, origin="Live", services=("auth",))
    seed_detection(conn, project_id, threshold=3, window_minutes=5, look_back_hours=0)
    start = window_start(datetime.now(UTC) - timedelta(hours=1), 5)
    ids = insert_logs(conn, project_id, burst_records("auth", message, start + timedelta(seconds=5), 3), origin="Live")

    results = _drain(conn, project_id, "example")
    assert sum(r.incidents_opened for r in results) == 1
    [incident] = incidents_for(conn, project_id)
    [row] = detection_rows(conn, project_id)
    [event] = incident_events_for(conn, incident["id"])
    assert row["log_record_ids"] == sorted(ids)
    assert (event["type"], event["outbox_count"], event["investigation_id"], event["origin"]) == (
        "incident.created", 1, None, "Live")
    VALIDATOR.validate(event["payload"])
    payload = event["payload"]
    assert {k: v for k, v in payload.items() if k != "window"} == {
        "source": "auto:logs", "detectionRecordId": str(row["id"]), "recordCount": 3, "lookBack": False,
        "messagePattern": "password=[REDACTED:assignment] rejected for user <n>",
    }
    assert (datetime.fromisoformat(payload["window"]["start"]), datetime.fromisoformat(payload["window"]["end"]),
            payload["window"]["minutes"]) == (start, start + timedelta(minutes=5), 5)
    _assert_no_message_text(payload, {message}, "example")
    assert _all(conn, "SELECT id FROM investigations WHERE project_id = %s", project_id) == []
    assert _all(conn, "SELECT id FROM investigation_jobs WHERE project_id = %s", project_id) == []
