"""
Property 11: incident content is derived, redacted and bounded (task 4.12).

For any burst, the title is the redacted "service: pattern" truncated to 300 characters; the description holds the
record count, highest level, service, redacted pattern, first and last logged time, window, threshold and window
length, the "created automatically, no model, not investigated" statement and the ids and redacted excerpts (at most
300 characters each) of the first min(5, count) records; severity is Medium, High or Critical for a highest level of
warn, error or fatal; a service is linked if and only if a project service has exactly the burst's service name, and
the project's services are left unchanged; no stored text holds a secret and the description is at most 20,000
characters.

Seeded `random.Random` generators (the repo uses no Hypothesis). Messages embed the fake secrets of the "redaction"
vectors in testdata/detection-vectors.json, short or inside long filler, including placements around the 300-character
cuts of the pattern and the excerpts. The pure checks call `build_incident` directly with 1 to 50 records; the stored
check runs the real detector against a throwaway PostgreSQL (Docker) with 2 to 50 records per burst (a burst needs at
least the minimum threshold of 2) and reads the incidents, detection records and incident events back. All data is
test data in throwaway projects; every secret is fake.

**Validates: Requirements 7.2, 7.3, 7.4, 7.5, 7.7, 7.8, 14.5**
"""

from __future__ import annotations

import json
import random
import re
import uuid
from collections.abc import Iterable, Iterator, Mapping
from dataclasses import dataclass
from datetime import UTC, datetime, timedelta
from typing import Any

import psycopg

from hauntops_worker.detection import (
    Burst,
    BurstRecord,
    DetectionSettings,
    build_incident,
    created_event_payload,
    pattern,
    window_start,
)
from hauntops_worker.safety import redact, truncate
from tests.conftest import (
    REPO,
    _all,
    detection_rows,
    incident_events_for,
    incidents_for,
    insert_logs,
    run_detection_until_idle,
    seed_detection,
    seed_project,
)

SEED = 411
PURE_ROUNDS = 200
STORED_ROUNDS = 6

TITLE_MAX = 300
EXCERPT_MAX = 300
DESCRIPTION_MAX = 20_000
SAMPLES = 5

LEVEL_ORDER = ("Trace", "Debug", "Info", "Warn", "Error", "Fatal")
MINIMUMS = ("Warn", "Error", "Fatal")
SEVERITY = {"Warn": "Medium", "Error": "High", "Fatal": "Critical"}
WINDOW_MINUTES = (1, 2, 5, 15, 60)  # all divide 60, so BASE (midnight UTC) is aligned to each
BASE = datetime(2026, 3, 2, tzinfo=UTC)

SERVICES = ("orders", "payments", "checkout-api", "Inventory Service", "ledger")
FILLER = ("lorem", "ipsum", "dolor", "sit", "amet", "upstream", "retry", "queue", "worker", "request")
LEADS = ("request failed:", "worker crashed;", "upstream rejected call", "")
EDGE_COUNTS = (1, 2, 4, 5, 6, 49, 50)

# ---------------------------------------------------------------------------------------------------------------------
# Fake secrets from the shared redaction vectors.
# ---------------------------------------------------------------------------------------------------------------------

VECTORS: dict[str, Any] = json.loads((REPO / "testdata" / "detection-vectors.json").read_text(encoding="utf-8"))
SECRET_VECTORS: list[dict[str, str]] = [v for v in VECTORS["redaction"] if v["input"] != v["expected"]]
_MARKER = re.compile(r"\[REDACTED:[a-z-]+\]")


def _hidden_values(vector: dict[str, str]) -> list[str]:
    """The parts of a vector's input that redaction replaced: the text between the expected output's literals."""
    literals = _MARKER.split(vector["expected"])
    match = re.fullmatch("(.+?)".join(re.escape(part) for part in literals), vector["input"], re.DOTALL)
    if match is None:
        raise ValueError(f"redaction vector {vector['name']!r}: expected output does not line up with the input")
    return list(match.groups())


def _needles(values: Iterable[str]) -> frozenset[str]:
    """
    Text that must never be stored: each hidden value of at least 8 characters, the same with whitespace collapsed
    (the message pattern collapses whitespace), and each whitespace-separated part of at least 12 characters (a
    private key body). Shorter values ("abc", "x") would match ordinary text such as record ids.
    """
    needles: set[str] = set()
    for value in values:
        for candidate in (value, " ".join(value.split())):
            if len(candidate) >= 8:
                needles.add(candidate)
        needles.update(part for part in value.split() if len(part) >= 12)
    return frozenset(needles)


SECRETS = _needles(value for vector in SECRET_VECTORS for value in _hidden_values(vector))

# ---------------------------------------------------------------------------------------------------------------------
# Generators.
# ---------------------------------------------------------------------------------------------------------------------


@dataclass(frozen=True)
class Rule:
    minimum: str
    threshold: int
    minutes: int

    def settings(self) -> DetectionSettings:
        return DetectionSettings(enabled=True, minimum_level=self.minimum, threshold=self.threshold,  # type: ignore[arg-type]
                                 window_minutes=self.minutes, look_back_hours=0)


@dataclass(frozen=True)
class Rec:
    id: uuid.UUID
    logged_at: datetime
    level: str
    message: str


@dataclass(frozen=True)
class Group:
    service: str
    window: datetime
    records: tuple[Rec, ...]  # the Matching_Records, ordered like the detector: (logged_at, str(id))


def _filler(rng: random.Random, length: int) -> str:
    """Plain words with no digits, hex words, quotes or secret-like keys, cut to `length` characters."""
    words: list[str] = []
    size = 0
    while size < length:
        word = rng.choice(FILLER)
        words.append(word)
        size += len(word) + 1
    return " ".join(words)[:length].rstrip()


def _body(rng: random.Random) -> str:
    """A secret-bearing message body: short, after long filler, straddling the 300-character cuts, or before filler."""
    secret = rng.choice(SECRET_VECTORS)["input"]
    lead = rng.choice(LEADS)
    layout = rng.choice(("short", "after-filler", "straddle", "before-filler"))
    if layout == "short":
        body = f"{lead} {secret}"
    elif layout == "after-filler":
        body = f"{_filler(rng, rng.randint(400, 3000))} {secret}"
    elif layout == "straddle":
        body = f"{_filler(rng, rng.randint(220, 300))} {secret}"
    else:
        body = f"{lead} {secret} {_filler(rng, rng.randint(400, 3000))}"
    return body.strip()


def _count(rng: random.Random, low: int) -> int:
    if rng.random() < 0.4:
        return max(low, rng.choice(EDGE_COUNTS))
    return rng.randint(low, 50)


def _rule(rng: random.Random, max_threshold: int) -> Rule:
    return Rule(minimum=rng.choice(MINIMUMS), threshold=rng.randint(2, max(2, max_threshold)),
                minutes=rng.choice(WINDOW_MINUTES))


def _service(rng: random.Random) -> str:
    if rng.random() < 0.25:
        return f"ledger-{'z' * rng.randint(100, 193)}"  # up to the 200-character service limit
    return rng.choice(SERVICES)


def _window(rng: random.Random, minutes: int) -> datetime:
    start = BASE + timedelta(minutes=minutes * rng.randint(0, 200))
    assert window_start(start, minutes) == start
    return start


def _near_misses(name: str) -> set[str]:
    """Names that differ from `name` only in case, whitespace or a suffix: never a link."""
    candidates = (name.upper(), name.capitalize(), f"{name} ", f" {name}", f"{name}-v2", name[:-1])
    return {c for c in candidates if c != name and c.strip() and len(c) <= 200}


def _registered_names(rng: random.Random, services: Iterable[str], linked: set[str]) -> set[str]:
    """Exact names for the linked services, some near misses of every service and an unrelated service."""
    service_set = set(services)
    names = set(linked) | {"billing"} if rng.random() < 0.5 else set(linked)
    for service in sorted(service_set):
        near = sorted(_near_misses(service) - service_set)
        names.update(rng.sample(near, rng.randint(0, len(near))))
    return names - (service_set - linked)


def _group(rng: random.Random, service: str, window: datetime, rule: Rule, count: int,
           noise: int = 0) -> tuple[Group, list[Rec]]:
    """
    `count` Matching_Records of one service, pattern and window, plus `noise` records of the same message below the
    minimum level. Messages differ only in an attempt number, so they share one pattern but not one excerpt.
    """
    body = _body(rng)
    matching = [lv for lv in MINIMUMS if LEVEL_ORDER.index(lv) >= LEVEL_ORDER.index(rule.minimum)]
    below = [lv for lv in LEVEL_ORDER if LEVEL_ORDER.index(lv) < LEVEL_ORDER.index(rule.minimum)]
    offsets = rng.sample(range(rule.minutes * 60_000), count + noise)

    def rec(offset: int, level: str) -> Rec:
        return Rec(id=uuid.UUID(int=rng.getrandbits(128)), logged_at=window + timedelta(milliseconds=offset),
                   level=level, message=f"{body} (attempt {rng.randint(1, 99_999)})")

    records = [rec(o, rng.choice(matching)) for o in offsets[:count]]
    extra = [rec(o, rng.choice(below)) for o in offsets[count:]]
    ordered = tuple(sorted(records, key=lambda r: (r.logged_at, str(r.id))))
    return Group(service=service, window=window, records=ordered), extra


@dataclass(frozen=True)
class PureCase:
    group: Group
    rule: Rule
    registered: dict[str, uuid.UUID]
    burst: Burst


def _pure_case(rng: random.Random) -> PureCase:
    count = _count(rng, 1)
    rule = _rule(rng, count)
    service = _service(rng)
    linked = {service} if rng.random() < 0.5 else set()
    registered = {name: uuid.UUID(int=rng.getrandbits(128)) for name in sorted(_registered_names(rng, [service], linked))}
    group, _ = _group(rng, service, _window(rng, rule.minutes), rule, count)
    shuffled = list(group.records)
    rng.shuffle(shuffled)  # the detector orders the records itself
    burst = Burst.from_records(service, group.window, rule.minutes,
                               [BurstRecord(id=r.id, logged_at=r.logged_at, level=r.level, message=r.message,
                                            origin=rng.choice(("Demo", "Live"))) for r in shuffled])
    return PureCase(group=group, rule=rule, registered=registered, burst=burst)


# ---------------------------------------------------------------------------------------------------------------------
# Checks.
# ---------------------------------------------------------------------------------------------------------------------


def _iso(dt: datetime) -> str:
    return dt.astimezone(UTC).isoformat(timespec="seconds")


def _strings(value: Any) -> Iterator[str]:
    """Every string inside a row or JSON payload."""
    if isinstance(value, str):
        yield value
    elif isinstance(value, Mapping):
        for item in value.values():
            yield from _strings(item)
    elif isinstance(value, list | tuple):
        for item in value:
            yield from _strings(item)


def _assert_no_secret(label: str, texts: Iterable[str]) -> None:
    for text in texts:
        leaked = sorted(s for s in SECRETS if s in text)
        assert not leaked, f"{label}: secret-like value(s) {leaked!r} stored in {text[:300]!r}"


def _assert_incident(label: str, group: Group, rule: Rule, registered: Mapping[str, uuid.UUID], *, title: str,
                     description: str, severity: str, service_id: uuid.UUID | None) -> None:
    records = group.records
    count = len(records)
    highest = max((r.level for r in records), key=LEVEL_ORDER.index)
    message_pattern = pattern(records[0].message)

    # Title: the redacted service and pattern, truncated to 300 characters.
    # Pieces are redacted whole, then cut; the joined title is not redacted again (the pattern is already redacted).
    assert title == truncate(f"{redact(group.service)}: {message_pattern}", TITLE_MAX), label
    assert len(title) <= TITLE_MAX, label

    # Description: bounded, automatic, and every fact of the burst.
    assert len(description) <= DESCRIPTION_MAX, f"{label}: description has {len(description)} characters"
    for phrase in ("Created automatically from stored log records", "No model was used", "has not been investigated"):
        assert phrase in description, f"{label}: description lacks {phrase!r}"
    lines = description.split("\n")  # not splitlines(): excerpts may hold \x1c, which splitlines() splits on
    window_end = group.window + timedelta(minutes=rule.minutes)
    for line in (
        f"Service: {group.service}",
        f"Message pattern: {message_pattern}",
        f"Records: {count}",
        f"Highest level: {highest.lower()}",
        f"First record: {_iso(records[0].logged_at)}",
        f"Last record: {_iso(records[-1].logged_at)}",
        f"Window: {_iso(group.window)} to {_iso(window_end)} (UTC)",
        (f"Rule: at least {rule.threshold} records at level {rule.minimum.lower()} or above "
         f"in a {rule.minutes}-minute window."),
    ):
        assert line in lines, f"{label}: description lacks the line {line[:200]!r}"

    # Samples: the first min(5, count) records by logged time, each with its id and redacted, bounded excerpt.
    shown = min(SAMPLES, count)
    assert f"Sample records ({shown} of {count}):" in lines, label
    sample_lines = [line for line in lines if line.startswith("- ")]
    assert len(sample_lines) == shown, f"{label}: {len(sample_lines)} sample lines for {count} records"
    for line, record in zip(sample_lines, records[:shown], strict=True):
        assert line.startswith(f"- {record.id} "), f"{label}: sample order {line[:60]!r}, expected {record.id}"
        excerpt = line.split(": ", 1)[1]
        assert excerpt == truncate(redact(record.message), EXCERPT_MAX), f"{label}: excerpt of {record.id}"
        assert len(excerpt) <= EXCERPT_MAX, f"{label}: excerpt of {record.id} has {len(excerpt)} characters"
    for record in records[shown:]:
        assert str(record.id) not in description, f"{label}: record {record.id} beyond the samples is shown"

    # Severity: the fixed level rule.
    assert severity == SEVERITY[highest], f"{label}: {highest} gave {severity}"

    # Service link: exact name only; otherwise named as not registered.
    linked = group.service in registered
    assert service_id == (registered[group.service] if linked else None), f"{label}: service link"
    assert ("is not registered in the project" in description) == (not linked), f"{label}: not-registered note"
    if not linked:
        assert f'"{group.service}" is not registered in the project' in description, label


# ---------------------------------------------------------------------------------------------------------------------
# Tests.
# ---------------------------------------------------------------------------------------------------------------------


def test_the_fake_secrets_come_from_the_redaction_vectors() -> None:
    assert len(SECRET_VECTORS) >= 20, "too few secret-bearing redaction vectors"
    assert {"hunter2-test", "hauntops:test-password", "TESTONLYNOTAKEY", "AKIAEXAMPLE000000000"} <= SECRETS
    for vector in SECRET_VECTORS:
        assert redact(vector["input"]) == vector["expected"], vector["name"]
        # Correctly redacted text never trips the check, so a failure below is a stored secret, not noise.
        assert not [s for s in SECRETS if s in vector["expected"]], vector["name"]


def test_build_incident_content_is_derived_from_the_burst_and_bounded() -> None:
    rng = random.Random(SEED)
    for round_no in range(PURE_ROUNDS):
        case = _pure_case(rng)
        label = f"pure round {round_no} ({case.group.service[:20]}, {len(case.group.records)} records)"
        draft = build_incident(case.burst, case.rule.settings(), case.registered, datetime.now(UTC), False,
                               project_id=uuid.UUID(int=rng.getrandbits(128)),
                               project_origin=rng.choice(("Demo", "Live")))
        _assert_incident(label, case.group, case.rule, case.registered, title=draft.title,
                         description=draft.description, severity=draft.severity, service_id=draft.service_id)


def test_build_incident_and_its_event_store_no_secret_from_the_records() -> None:
    rng = random.Random(SEED + 1)
    for round_no in range(PURE_ROUNDS):
        case = _pure_case(rng)
        label = f"pure round {round_no} ({case.group.service[:20]}, {len(case.group.records)} records)"
        draft = build_incident(case.burst, case.rule.settings(), case.registered, datetime.now(UTC), False,
                               project_id=uuid.UUID(int=rng.getrandbits(128)), project_origin="Demo")
        event = created_event_payload(uuid.UUID(int=rng.getrandbits(128)), case.burst, False).model_dump(mode="json")
        # The pattern is stored in detection_records.message_pattern and in the event payload.
        _assert_no_secret(label, [draft.title, draft.description, case.burst.pattern, *_strings(event)])


def test_stored_auto_incidents_are_derived_redacted_and_bounded(conn: psycopg.Connection[Any]) -> None:
    rng = random.Random(SEED + 2)
    for round_no in range(STORED_ROUNDS):
        label = f"stored round {round_no}"
        services = rng.sample([*SERVICES, f"ledger-{'z' * rng.randint(100, 193)}"], rng.randint(1, 3))
        counts = [_count(rng, 2) for _ in services]
        rule = _rule(rng, min(counts))
        origin = rng.choice(("Demo", "Live"))
        linked = {s for s in services if rng.random() < 0.5}
        names = _registered_names(rng, services, linked)

        project_id = seed_project(conn, origin=origin, services=tuple(sorted(names)), name=label)
        services_sql = "SELECT * FROM project_services WHERE project_id = %s ORDER BY id"
        before = _all(conn, services_sql, project_id)
        registered = {row["name"]: row["id"] for row in before}
        seed_detection(conn, project_id, minimum_level=rule.minimum, threshold=rule.threshold,
                       window_minutes=rule.minutes, look_back_hours=0)

        windows = [_window(rng, rule.minutes) for _ in range(2)]
        groups: list[Group] = []
        rows: list[dict[str, Any]] = []
        for service, count in zip(services, counts, strict=True):
            group, noise = _group(rng, service, rng.choice(windows), rule, count, noise=rng.randint(0, 3))
            groups.append(group)
            rows += [{"id": r.id, "at": r.logged_at, "service": service, "message": r.message, "level": r.level}
                     for r in (*group.records, *noise)]
        rng.shuffle(rows)
        insert_logs(conn, project_id, rows, origin=origin)

        results = run_detection_until_idle(conn, project_id)
        assert results and all(r.status == "completed" and r.error is None for r in results), f"{label}: {results}"
        assert sum(r.incidents_opened for r in results) == len(groups), f"{label}: {results}"

        detections = {d["service"]: d for d in detection_rows(conn, project_id)}
        assert sorted(detections) == sorted(services), label
        incidents = {i["id"]: i for i in incidents_for(conn, project_id)}
        assert len(incidents) == len(groups), label
        for group in groups:
            glabel = f"{label} ({group.service[:20]}, {len(group.records)} records)"
            detection = detections[group.service]
            assert detection["outcome"] == "Opened", glabel
            assert detection["record_count"] == len(group.records), glabel
            assert detection["log_record_ids"] == sorted(r.id for r in group.records), glabel
            assert detection["message_pattern"] == pattern(group.records[0].message), glabel
            assert detection["highest_level"] == max((r.level for r in group.records), key=LEVEL_ORDER.index), glabel
            incident = incidents[detection["incident_id"]]
            _assert_incident(glabel, group, rule, registered, title=incident["title"],
                             description=incident["description"], severity=incident["severity"],
                             service_id=incident["service_id"])
            events = incident_events_for(conn, incident["id"])
            assert events, glabel
            _assert_no_secret(glabel, [*_strings(incident), *_strings(detection), *_strings(events)])

        # Detection links a service only by exact name and never registers one.
        assert _all(conn, services_sql, project_id) == before, f"{label}: project_services changed"
