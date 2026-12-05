"""
Property 16: a failed cycle preserves progress and backs off (task 4.16).

A seeded random.Random builds a project with 2 to 6 bursts, one per service, so every burst opens its own
Auto_Incident whatever the message pattern is. The records are either look-back records (stored before enabling)
or live records (stored after enabling with a look-back of 0 hours). A few clean cycles that read one record each
move the cursor part of the way. Then `detection.build_incident` is patched to raise an error whose message holds a
fake secret from testdata/detection-vectors.json, sometimes padded past 1,000 characters, after letting a random
number of bursts open first. One to four consecutive failed cycles must each:
- keep every cursor, the look-back period and the scanned counts as they were before the cycle;
- store the error redacted (no secret) and at most 1,000 characters, with its time, and release the lease;
- schedule `next_run_at = last_error_at + backoff_seconds(failures, base, max)` (bounded exponential backoff);
- keep the bursts committed before the failure and count them once.
A clean cycle afterwards processes the same records: every burst ends with exactly one detection record linking all
its records, one incident each, the error cleared and every record scanned once. A failure after that success starts
the backoff again from the first step. All data is test data in throwaway projects.

**Validates: Requirements 10.5**
"""

from __future__ import annotations

import json
import random
import uuid
from collections import defaultdict
from collections.abc import Callable
from datetime import UTC, datetime, timedelta
from typing import Any

import psycopg
import pytest

from hauntops_worker import detection
from hauntops_worker.detection import (
    CycleResult,
    DetectionLimits,
    IncidentDraft,
    window_start,
)
from hauntops_worker.jobs import backoff_seconds
from tests.conftest import (
    REPO,
    burst_records,
    detection_limits,
    detection_rows,
    detector_state,
    incidents_for,
    insert_logs,
    run_detection_cycle,
    run_detection_until_idle,
    seed_detection,
    seed_project,
)

SEED = 16
ROUNDS = 4
ERROR_LIMIT = 1000
VECTORS = REPO / "testdata" / "detection-vectors.json"
# Redaction vector name -> the fake secret inside its input. Checked against the vector before use.
SECRETS = {
    "aws-access-key": "AKIAEXAMPLE000000000",
    "github-token": "ghp_notARealTokenJustTestData000000",
    "jwt": "eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiJ0ZXN0In0.c2lnbmF0dXJlLW5vdC1yZWFs",
    "bearer-header": "test-token-not-real-0001",
    "url-credentials": "test-password",
    "assignment-password": "hunter2-test",
    "private-key": "TESTONLYNOTAKEY",
    "multiple-kinds": "ghp_notARealTokenJustTestData000000",
}
# detector_states columns a failed cycle must leave exactly as they were.
PROGRESS = ("live_cursor_ingested_at", "live_cursor_id", "look_back_due", "look_back_from", "look_back_until",
            "look_back_cursor_logged_at", "look_back_cursor_id", "records_scanned_total", "look_back_scanned")


class InjectedFailure(RuntimeError):
    """The error the patched build_incident raises. Test only."""


class FailingBuild:
    """
    Stands in for `detection.build_incident`. `allowed = None` always calls the real function; otherwise it lets
    `allowed` more calls through and then raises InjectedFailure with `message` on every call.
    """

    def __init__(self, real: Callable[..., IncidentDraft], message: str) -> None:
        self.real = real
        self.message = message
        self.allowed: int | None = None

    def __call__(self, *args: Any, **kwargs: Any) -> IncidentDraft:
        if self.allowed is not None:
            if self.allowed <= 0:
                raise InjectedFailure(self.message)
            self.allowed -= 1
        return self.real(*args, **kwargs)


def _secret_vectors() -> list[tuple[str, str, str]]:
    """(name, input, secret) for the SECRETS vectors; the secret is in the input and not in the redacted value."""
    by_name = {v["name"]: v for v in json.loads(VECTORS.read_text(encoding="utf-8"))["redaction"]}
    vectors: list[tuple[str, str, str]] = []
    for name, secret in SECRETS.items():
        vector = by_name[name]
        assert secret in vector["input"] and secret not in vector["expected"], name
        vectors.append((name, vector["input"], secret))
    return vectors


def _bursts(rng: random.Random, prefix: str, count: int, threshold: int, minutes: int) -> list[list[dict[str, Any]]]:
    """`count` bursts, each of threshold to threshold + 2 records of its own service in one window 10-90 min ago."""
    now = datetime.now(UTC)
    bursts: list[list[dict[str, Any]]] = []
    for i in range(count):
        service = f"{prefix}-svc-{i}"
        start = (window_start(now - timedelta(minutes=rng.randint(10, 90)), minutes)
                 + timedelta(seconds=rng.randint(0, 20)))
        bursts.append(burst_records(service, f"Upstream call failed in {service} (test data)", start,
                                    rng.randint(threshold, threshold + 2), level=rng.choice(("Error", "Fatal"))))
    return bursts


def _insert(conn: psycopg.Connection[Any], project_id: uuid.UUID, rng: random.Random,
            bursts: list[list[dict[str, Any]]]) -> dict[str, list[uuid.UUID]]:
    """Insert every burst's records in shuffled order in one batch. Returns service -> sorted record ids."""
    records = [r for burst in bursts for r in burst]
    rng.shuffle(records)
    ids: dict[str, list[uuid.UUID]] = defaultdict(list)
    for record, record_id in zip(records, insert_logs(conn, project_id, records), strict=True):
        ids[record["service"]].append(record_id)
    return {service: sorted(v) for service, v in ids.items()}


def _assert_failed(conn: psycopg.Connection[Any], project_id: uuid.UUID, before: dict[str, Any],
                   result: CycleResult | None, *, delay: int, opened: int, look_back_hours: int, secret: str,
                   label: str) -> None:
    assert result is not None, label
    assert (result.status, result.records_scanned, result.incidents_opened, result.pending) == \
        ("failed", 0, opened, True), f"{label}: {result}"
    assert result.error is not None and secret not in result.error and len(result.error) <= ERROR_LIMIT, label

    state = detector_state(conn, project_id)
    assert state is not None, label
    # Progress is kept: no unprocessed record is marked as processed.
    assert {k: state[k] for k in PROGRESS} == {k: before[k] for k in PROGRESS}, label
    # The error is stored redacted and bounded, with its time.
    error = state["last_error"]
    assert error is not None and error.startswith(f"{InjectedFailure.__name__}: "), f"{label}: {error!r}"
    assert secret not in error and "[REDACTED:" in error and len(error) <= ERROR_LIMIT, f"{label}: {error!r}"
    assert state["last_error_at"] is not None and state["last_run_at"] == state["last_error_at"], label
    # Bounded exponential backoff, and the lease is released.
    assert state["next_run_at"] - state["last_error_at"] == timedelta(seconds=delay), label
    assert (state["locked_by"], state["lease_expires_at"], state["pending"], state["records_scanned_last"]) == \
        (None, None, True, 0), label
    # Bursts committed before the failure stay and are counted once.
    look_back_active = before["look_back_due"] and look_back_hours > 0
    assert state["incidents_opened_last"] == opened, label
    assert state["incidents_opened_total"] == before["incidents_opened_total"] + opened, label
    assert state["look_back_opened"] == before["look_back_opened"] + (opened if look_back_active else 0), label
    assert state["look_back_state"] == ("Failed" if look_back_active else before["look_back_state"]), label


def _fail(conn: psycopg.Connection[Any], project_id: uuid.UUID, failing: FailingBuild, limits: DetectionLimits, *,
          failure_no: int, opened: int, look_back_hours: int, secret: str, label: str) -> None:
    """Run one cycle that opens `opened` bursts and then fails; check it as the `failure_no`-th failure in a row."""
    before = detector_state(conn, project_id)
    assert before is not None, label
    rows_before = len(detection_rows(conn, project_id))
    failing.allowed = opened
    result = run_detection_cycle(conn, project_id, limits=limits)
    _assert_failed(conn, project_id, before, result,
                   delay=backoff_seconds(failure_no, limits.backoff_base_seconds, limits.backoff_max_seconds),
                   opened=opened, look_back_hours=look_back_hours, secret=secret, label=label)
    assert len(detection_rows(conn, project_id)) == rows_before + opened, label


def _assert_clean(conn: psycopg.Connection[Any], project_id: uuid.UUID, failing: FailingBuild,
                  limits: DetectionLimits, expected: dict[str, list[uuid.UUID]], *, total: int,
                  look_back_records: int, label: str) -> None:
    """A clean run processes the same records: one detection record and incident per burst, the error cleared."""
    failing.allowed = None
    results = run_detection_until_idle(conn, project_id, limits=limits)
    assert results and all(r.status == "completed" and r.error is None for r in results), f"{label}: {results}"
    assert not results[-1].pending, f"{label}: {results}"

    state = detector_state(conn, project_id)
    assert state is not None, label
    assert (state["last_error"], state["last_error_at"], state["pending"]) == (None, None, False), label
    assert state["records_scanned_total"] == total and state["look_back_scanned"] == look_back_records, label
    rows = detection_rows(conn, project_id)
    assert len(rows) == len(expected), label
    assert {r["service"]: (r["outcome"], r["record_count"], r["log_record_ids"]) for r in rows} == \
        {service: ("Opened", len(ids), ids) for service, ids in expected.items()}, label
    incidents = incidents_for(conn, project_id, source="auto:logs")
    assert len(incidents) == len(expected) == state["incidents_opened_total"], label
    assert sorted(i["id"] for i in incidents) == sorted(r["incident_id"] for r in rows), label


def test_a_failed_cycle_keeps_progress_stores_a_redacted_error_and_backs_off(
        conn: psycopg.Connection[Any], monkeypatch: pytest.MonkeyPatch) -> None:
    rng = random.Random(SEED)
    vectors = _secret_vectors()
    real = detection.build_incident
    for round_no in range(ROUNDS):
        look_back = rng.random() < 0.5
        hours = 2 if look_back else 0
        name, vector_input, secret = rng.choice(vectors)
        padding = " filler" * rng.choice((0, 40, 400))  # 400 pushes the message past the 1,000-character limit
        failing = FailingBuild(real, f"could not build the incident: {vector_input} |{padding}")
        monkeypatch.setattr(detection, "build_incident", failing)

        threshold = rng.randint(2, 4)
        minutes = rng.choice((1, 2, 5))
        n = rng.randint(2, 6)
        base = rng.randint(1, 30)
        maximum = rng.randint(base, base * 10)
        limits = detection_limits(backoff_base_seconds=base, backoff_max_seconds=maximum)
        one_record = detection_limits(max_records=1, backoff_base_seconds=base, backoff_max_seconds=maximum)
        label = f"round {round_no}, {'look-back' if look_back else 'live'}, {n} bursts, vector {name}"

        project_id = seed_project(conn, name=label)
        bursts = _bursts(rng, f"r{round_no}", n, threshold, minutes)
        settings = {"threshold": threshold, "window_minutes": minutes, "look_back_hours": hours}
        if look_back:  # stored before enabling: look-back records
            expected = _insert(conn, project_id, rng, bursts)
            seed_detection(conn, project_id, **settings)
        else:  # stored after enabling: live records
            seed_detection(conn, project_id, **settings)
            expected = _insert(conn, project_id, rng, bursts)
        total = sum(len(ids) for ids in expected.values())

        # Some clean progress first, one record per cycle, so the cursor usually points into the records.
        for _ in range(rng.randint(0, n - 1)):
            result = run_detection_cycle(conn, project_id, limits=one_record)
            assert result is not None and result.status == "completed" and result.pending, f"{label}: {result}"
        remaining = n - len(detection_rows(conn, project_id))
        assert remaining >= 1, label

        # Consecutive failures: the first lets some bursts open before it raises, the later ones raise at once.
        opened_first = rng.randint(0, remaining - 1)
        failures = rng.randint(1, 4)
        for failure_no in range(1, failures + 1):
            _fail(conn, project_id, failing, limits, failure_no=failure_no,
                  opened=opened_first if failure_no == 1 else 0, look_back_hours=hours, secret=secret,
                  label=f"{label}, failure {failure_no} of {failures}")

        _assert_clean(conn, project_id, failing, limits, expected, total=total,
                      look_back_records=total if look_back else 0, label=f"{label}, clean run")
        state = detector_state(conn, project_id)
        assert state is not None and state["look_back_state"] == ("Completed" if look_back else "Skipped"), label

        # A success resets the backoff: the next failure waits the first step again.
        extra = _insert(conn, project_id, rng, _bursts(rng, f"r{round_no}-extra", 1, threshold, minutes))
        _fail(conn, project_id, failing, limits, failure_no=1, opened=0, look_back_hours=hours, secret=secret,
              label=f"{label}, failure after a success")
        _assert_clean(conn, project_id, failing, limits, expected | extra,
                      total=total + sum(len(ids) for ids in extra.values()),
                      look_back_records=total if look_back else 0, label=f"{label}, clean run after a success")
