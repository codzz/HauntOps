"""
Property 4: Matching and windowing are deterministic functions of the records and settings.

For any set of log records and settings, a record is counted if and only if its level rank is at least the minimum
level's rank; two records share a Detection_Group if and only if they have the same project, exact service and equal
Message_Pattern; and each record's window start is the largest multiple of `window_minutes` (from the epoch, UTC)
not after its logged time, including exact boundaries.

Seeded `random.Random` generators (the repo uses no Hypothesis). The pure checks need no database; the cycle check
runs the real detector against a throwaway PostgreSQL (Docker) and compares its detection records with an
independent model of the rules. All data is test data in throwaway projects.

**Validates: Requirements 3.1, 3.3, 3.4, 3.8**
"""

from __future__ import annotations

import calendar
import random
import uuid
from collections.abc import Callable
from datetime import UTC, datetime, timedelta, timezone
from typing import Any

import psycopg
import pytest

from hauntops_worker.detection import (
    is_matching,
    level_rank,
    matching_levels,
    pattern,
    window_start,
)

from .conftest import (
    detection_limits,
    detection_rows,
    insert_logs,
    run_detection_until_idle,
    seed_detection,
    seed_project,
)

# The required order, written out here so the model does not reuse the module's table.
ORDER: tuple[str, ...] = ("trace", "debug", "info", "warn", "error", "fatal")
STORED_LEVELS: tuple[str, ...] = ("Trace", "Debug", "Info", "Warn", "Error", "Fatal")  # LogSeverity names
MINIMUMS: tuple[str, ...] = ("Warn", "Error", "Fatal")
UNKNOWN_LEVELS: tuple[str, ...] = ("", "warning", "critical", "err", "notice", "verbose", "5")
WINDOW_CHOICES: tuple[int, ...] = (1, 5, 7, 15, 60)
EPOCH = datetime(1970, 1, 1, tzinfo=UTC)
MICRO = timedelta(microseconds=1)
OFFSETS_MINUTES: tuple[int, ...] = (-720, -330, -60, 0, 345, 600, 840)

# Exact service names: case and a trailing space make different services.
SERVICES: tuple[str, ...] = ("checkout", "Checkout", "checkout-api", "checkout ")
# Message templates: ids, numbers and quoted values vary inside one template; case differs between the first two.
TEMPLATES: tuple[Callable[[random.Random], str], ...] = (
    lambda r: f"timeout after {r.randint(1, 99_999)}ms",
    lambda r: f"Timeout after {r.randint(1, 99_999)}ms",
    lambda r: f"order {uuid.UUID(int=r.getrandbits(128))} failed: card '{r.randint(1000, 9999)}' declined",
    lambda r: "connection refused by upstream",
)


def _model_rank(level: str) -> int | None:
    name = level.strip().lower()
    return ORDER.index(name) if name in ORDER else None


def _model_matching(level: str, minimum: str) -> bool:
    rank = _model_rank(level)
    floor = _model_rank(minimum)
    assert floor is not None, minimum
    return rank is not None and rank >= floor


def _epoch_us(at: datetime) -> int:
    """Microseconds since the epoch via calendar.timegm, independent of the module's timedelta arithmetic."""
    utc = at.astimezone(UTC)
    return calendar.timegm(utc.timetuple()) * 1_000_000 + utc.microsecond


def _model_window_start(at: datetime, minutes: int) -> datetime:
    us = _epoch_us(at)
    size = minutes * 60 * 1_000_000
    return EPOCH + timedelta(microseconds=us - us % size)


def _random_zone(rng: random.Random) -> timezone:
    return timezone(timedelta(minutes=rng.choice(OFFSETS_MINUTES)))


def _level_variant(rng: random.Random, level: str) -> str:
    """The same level written in another case or with surrounding whitespace."""
    return rng.choice((level, level.lower(), level.upper(), f" {level} ", f"{level.lower()}\n"))


# ---------------------------------------------------------------------------------------------------------------------
# Pure checks.
# ---------------------------------------------------------------------------------------------------------------------


@pytest.mark.parametrize("seed", [4, 41, 4041])
def test_a_record_matches_iff_its_level_rank_is_at_least_the_minimum(seed: int) -> None:
    rng = random.Random(seed)
    for _ in range(2_000):
        minimum = rng.choice(MINIMUMS + tuple(m.lower() for m in MINIMUMS))
        if rng.random() < 0.2:
            level = rng.choice(UNKNOWN_LEVELS)
        else:
            level = _level_variant(rng, rng.choice(STORED_LEVELS))
        expected = _model_matching(level, minimum)
        assert is_matching(level, minimum) is expected, (level, minimum)
        assert is_matching(level, minimum) is is_matching(level, minimum)  # deterministic
        rank = _model_rank(level)
        if rank is None:
            with pytest.raises(ValueError):
                level_rank(level)
        else:
            assert level_rank(level) == rank


def test_the_sql_level_filter_equals_is_matching() -> None:
    for minimum in MINIMUMS:
        floor = ORDER.index(minimum.lower())
        assert set(matching_levels(minimum)) == {name for name in ORDER if ORDER.index(name) >= floor}
        for stored in STORED_LEVELS:
            # The cycle filters with `lower(level) = ANY(matching_levels(minimum))`.
            assert (stored.lower() in matching_levels(minimum)) is is_matching(stored, minimum), (stored, minimum)


@pytest.mark.parametrize("seed", [4, 41, 4041])
def test_window_start_is_the_largest_multiple_not_after_the_logged_time(seed: int) -> None:
    rng = random.Random(seed)
    lo, hi = _epoch_us(datetime(1971, 1, 1, tzinfo=UTC)), _epoch_us(datetime(2100, 1, 1, tzinfo=UTC))
    for _ in range(2_000):
        minutes = rng.randint(1, 60)
        size = timedelta(minutes=minutes)
        at = (EPOCH + timedelta(microseconds=rng.randint(lo, hi))).astimezone(_random_zone(rng))
        start = window_start(at, minutes)

        assert start == _model_window_start(at, minutes), (at, minutes)
        assert _epoch_us(start) % (minutes * 60 * 1_000_000) == 0, (at, minutes)
        assert start <= at < start + size, (at, minutes)  # largest multiple not after `at`
        assert start.utcoffset() == timedelta(0)
        assert window_start(at.astimezone(UTC), minutes) == start  # the zone the time is written in does not matter
        assert window_start(at, minutes) == start  # deterministic


@pytest.mark.parametrize("seed", [4, 41, 4041])
def test_exact_window_boundaries_start_their_own_window(seed: int) -> None:
    rng = random.Random(seed)
    lo, hi = _epoch_us(datetime(1971, 1, 1, tzinfo=UTC)), _epoch_us(datetime(2100, 1, 1, tzinfo=UTC))
    for _ in range(1_000):
        minutes = rng.randint(1, 60)
        size_us = minutes * 60 * 1_000_000
        boundary = EPOCH + timedelta(microseconds=rng.randint(lo, hi) // size_us * size_us)
        shown = boundary.astimezone(_random_zone(rng))
        assert window_start(shown, minutes) == boundary, (boundary, minutes)
        assert window_start(shown - MICRO, minutes) == boundary - timedelta(minutes=minutes), (boundary, minutes)
        assert window_start(shown + timedelta(minutes=minutes) - MICRO, minutes) == boundary, (boundary, minutes)


def test_window_start_rejects_a_naive_time_and_a_zero_length() -> None:
    with pytest.raises(ValueError):
        window_start(datetime(2026, 1, 15, 10, 0), 5)
    with pytest.raises(ValueError):
        window_start(datetime(2026, 1, 15, 10, 0, tzinfo=UTC), 0)


# ---------------------------------------------------------------------------------------------------------------------
# The cycle against an independent model.
# ---------------------------------------------------------------------------------------------------------------------

type _Key = tuple[str, str, datetime]  # (exact service, Message_Pattern, window start in UTC)


def _expected_bursts(records: list[dict[str, Any]], ids: list[uuid.UUID], minimum: str, threshold: int,
                     minutes: int) -> dict[_Key, list[uuid.UUID]]:
    """The model: counted iff matching, grouped by exact service and pattern, windowed from the epoch in UTC."""
    groups: dict[_Key, list[uuid.UUID]] = {}
    for record, record_id in zip(records, ids, strict=True):
        if not _model_matching(record["level"], minimum):
            continue
        key = (record["service"], pattern(record["message"]), _model_window_start(record["at"], minutes))
        groups.setdefault(key, []).append(record_id)
    return {key: sorted(group) for key, group in groups.items() if len(group) >= threshold}


def _actual_bursts(conn: psycopg.Connection[Any], project_id: uuid.UUID, minutes: int) -> dict[_Key, list[uuid.UUID]]:
    actual: dict[_Key, list[uuid.UUID]] = {}
    for row in detection_rows(conn, project_id):
        start = row["window_start"].astimezone(UTC)
        key = (row["service"], row["message_pattern"], start)
        assert key not in actual, f"two detection records for {key}"
        assert row["window_minutes"] == minutes
        assert row["window_end"] == start + timedelta(minutes=minutes)
        assert row["record_count"] == len(row["log_record_ids"])
        actual[key] = sorted(row["log_record_ids"])
    return actual


def _random_cells(rng: random.Random, base: datetime, minutes: int, threshold: int,
                  minimum: str) -> list[dict[str, Any]]:
    """Records in a few (service, template, window) cells, with counts around the threshold and mixed levels."""
    size_us = minutes * 60 * 1_000_000
    records: list[dict[str, Any]] = []
    below = STORED_LEVELS[: ORDER.index(minimum.lower())]
    at_or_above = STORED_LEVELS[ORDER.index(minimum.lower()):]
    for _ in range(rng.randint(8, 14)):
        service = rng.choice(SERVICES)
        template = rng.choice(TEMPLATES)
        k = rng.randrange(4)
        for _ in range(rng.randint(1, threshold + 3)):
            offset_us = rng.choice((0, size_us - 1, rng.randrange(size_us)))  # both edges of a window and inside
            at = base + timedelta(microseconds=k * size_us + offset_us)
            level = rng.choice(at_or_above) if rng.random() < 0.7 else rng.choice(below)
            records.append({"at": at.astimezone(_random_zone(rng)), "service": service, "message": template(rng),
                            "level": level})
    return records


def _fixed_cases(base: datetime, minutes: int, threshold: int, minimum: str) -> list[dict[str, Any]]:
    """
    Boundary case for one project: `threshold` records exactly at the start of window 1 (a burst there) and
    `threshold - 1` matching records at the last microsecond of window 0 together with `threshold` records one level
    below the minimum (no burst in window 0: those are not counted).
    """
    size = timedelta(minutes=minutes)
    one_below = STORED_LEVELS[ORDER.index(minimum.lower()) - 1]
    at_minimum = STORED_LEVELS[ORDER.index(minimum.lower())]
    records = [{"at": base + size, "service": "boundary", "message": f"boundary check {i}", "level": at_minimum}
               for i in range(threshold)]
    records += [{"at": base + size - MICRO, "service": "boundary", "message": f"boundary check {i}",
                 "level": at_minimum} for i in range(threshold - 1)]
    records += [{"at": base + size - MICRO, "service": "boundary", "message": f"boundary check {i}",
                 "level": one_below} for i in range(threshold)]
    return records


def _split_case(base: datetime, minutes: int, threshold: int, minimum: str) -> list[dict[str, Any]]:
    """`threshold - 1` matching records of one group and window. Two projects together reach the threshold."""
    at_minimum = STORED_LEVELS[ORDER.index(minimum.lower())]
    return [{"at": base + timedelta(minutes=2 * minutes, seconds=i), "service": "checkout",
             "message": f"split across projects {i}", "level": at_minimum} for i in range(threshold - 1)]


@pytest.mark.parametrize("seed", [4, 41, 4041])
def test_detection_records_follow_matching_grouping_and_windowing(conn: psycopg.Connection[Any], seed: int) -> None:
    rng = random.Random(seed)
    minimum = rng.choice(MINIMUMS)
    threshold = rng.randint(2, 4)
    minutes = rng.choice(WINDOW_CHOICES)
    base = _model_window_start(datetime(2026, 1, 15, 10, 0, tzinfo=UTC), minutes)

    # Two projects with the same service names and message templates. The look-back is 0, so every record inserted
    # after enabling is a live record.
    projects = [seed_project(conn, services=("checkout",), name=f"matching {seed} {n}") for n in ("a", "b")]
    for project_id in projects:
        seed_detection(conn, project_id, minimum_level=minimum, threshold=threshold, window_minutes=minutes,
                       look_back_hours=0)
    sets: dict[uuid.UUID, list[dict[str, Any]]] = {}
    for n, project_id in enumerate(projects):
        records = _random_cells(rng, base, minutes, threshold, minimum) + _split_case(base, minutes, threshold, minimum)
        if n == 0:
            records += _fixed_cases(base, minutes, threshold, minimum)
        rng.shuffle(records)
        sets[project_id] = records

    ids = {project_id: insert_logs(conn, project_id, records) for project_id, records in sets.items()}
    for project_id in projects:
        results = run_detection_until_idle(conn, project_id, limits=detection_limits())
        assert results, "no detection cycle was claimed"
        assert all(r.status == "completed" for r in results), [r.status for r in results]

    for project_id in projects:
        expected = _expected_bursts(sets[project_id], ids[project_id], minimum, threshold, minutes)
        actual = _actual_bursts(conn, project_id, minutes)
        assert actual == expected, f"seed {seed}, minimum {minimum}, threshold {threshold}, window {minutes}"
        # Records of one project never count toward another project's group.
        assert all(pattern(f"split across projects {i}") != key[1]
                   for key in actual for i in range(threshold)), "records of two projects were grouped together"

    # The boundary case gave exactly one burst, in window 1, of the records at the minimum level.
    boundary = {key: group for key, group in _actual_bursts(conn, projects[0], minutes).items()
                if key[0] == "boundary"}
    assert list(boundary) == [("boundary", pattern("boundary check 0"), base + timedelta(minutes=minutes))]
    assert len(next(iter(boundary.values()))) == threshold
