"""
Test database: a throwaway PostgreSQL container with the schema from database/schema.sql, which is
generated from the API's EF Core migrations (scripts/export-schema.ps1). Requires Docker.
"""

from __future__ import annotations

import json
import subprocess
import sys
import uuid
from collections.abc import Iterator
from datetime import UTC, datetime, timedelta
from pathlib import Path
from typing import Any

import psycopg
import pytest
from psycopg.rows import dict_row
from testcontainers.community.postgres import PostgresContainer

from hauntops_worker.config import Settings
from hauntops_worker.detection import (
    CycleResult,
    DetectionLimits,
    claim_next_detection,
    run_cycle,
)

REPO = Path(__file__).resolve().parents[3]
SCHEMA = REPO / "database" / "schema.sql"
CONTRACTS = REPO / "contracts"

# Head commits of the demo fixture repositories (DEMO DATA). Fixed author, dates and LF endings make them
# identical on every machine.
FIXTURE_HEADS = {
    "inventory-service": "e9663d933bbc4d46f727de279a2276c2bd1f428d",
    "sample-ecommerce": "0c2c170d7cbbd8599c8c073fd0aff492f936ab27",
}


@pytest.fixture(scope="session")
def repos_root(tmp_path_factory: pytest.TempPathFactory) -> Path:
    """Builds the demo fixture repositories once per test session."""
    root = tmp_path_factory.mktemp("repos")
    out = subprocess.run([sys.executable, str(REPO / "demo" / "build_fixture_repos.py"), str(root)],
                         capture_output=True, text=True, check=True).stdout
    built = dict(line.split() for line in out.splitlines())
    assert built == FIXTURE_HEADS, "fixture repositories are not deterministic"
    return root


@pytest.fixture(scope="session")
def database_url() -> Iterator[str]:
    with PostgresContainer("postgres:17-alpine", driver=None) as pg:
        url = pg.get_connection_url()
        with psycopg.connect(url, autocommit=True) as conn:
            conn.execute(SCHEMA.read_text(encoding="utf-8"))
        yield url


@pytest.fixture
def conn(database_url: str) -> Iterator[psycopg.Connection[dict[str, Any]]]:
    with psycopg.connect(database_url, row_factory=dict_row, autocommit=True) as c:
        c.execute(
            "TRUNCATE outbox_messages, incident_events, evidence, log_records, agent_runs, investigation_jobs, investigations, "
            "incidents, project_services, project_members, projects, users CASCADE"
        )
    with psycopg.connect(database_url, row_factory=dict_row, autocommit=False) as c:
        yield c


@pytest.fixture
def settings(database_url: str, tmp_path: Path) -> Settings:
    return Settings(
        database_url=database_url, recordings_dir=tmp_path / "recordings", worker_id="test-worker",
        lease_seconds=30, retry_backoff_base_seconds=10, retry_backoff_max_seconds=300,
    )


def seed_job(
    conn: psycopg.Connection[Any],
    *,
    description: str = "Checkout requests fail with HTTP 500 since the latest deploy. Customers cannot place orders.",
    occurred_at: datetime | None = datetime(2026, 1, 15, 10, 0, tzinfo=UTC),
    services: tuple[str, ...] = ("orders", "payments"),
    max_attempts: int = 3,
    payload_override: dict[str, Any] | None = None,
) -> dict[str, uuid.UUID]:
    """Insert a project, incident, queued investigation and job, the way the API does. Test data only."""
    ids = {k: uuid.uuid4() for k in ("project", "incident", "investigation", "job", "user")}
    with conn.transaction(), conn.cursor() as cur:
        cur.execute("INSERT INTO projects (id, name, default_branch, origin, created_at) VALUES (%s, 'test project', 'main', 'Demo', now())",
                    (ids["project"],))
        for name in services:
            cur.execute("INSERT INTO project_services (id, project_id, name) VALUES (%s, %s, %s)", (uuid.uuid4(), ids["project"], name))
        cur.execute(
            """INSERT INTO incidents (id, project_id, title, description, severity, status, source, origin, occurred_at, created_at)
               VALUES (%s, %s, 'Checkout errors (test data)', %s, 'High', 'Investigating', 'manual', 'Demo', %s, now())""",
            (ids["incident"], ids["project"], description, occurred_at),
        )
        cur.execute(
            """INSERT INTO investigations (id, project_id, incident_id, status, model_origin, created_at)
               VALUES (%s, %s, %s, 'Queued', 'Recorded', now())""",
            (ids["investigation"], ids["project"], ids["incident"]),
        )
        payload = payload_override or {
            "schemaVersion": 1, "investigationId": str(ids["investigation"]), "incidentId": str(ids["incident"]),
            "projectId": str(ids["project"]), "requestedBy": str(ids["user"]), "requestedAt": datetime.now(UTC).isoformat(),
        }
        cur.execute(
            """INSERT INTO investigation_jobs (id, project_id, investigation_id, status, attempts, max_attempts, available_at,
                                                idempotency_key, payload, created_at, updated_at)
               VALUES (%s, %s, %s, 'Queued', 0, %s, now(), %s, %s::jsonb, now(), now())""",
            (ids["job"], ids["project"], ids["investigation"], max_attempts, f"investigation:{ids['investigation']}", json.dumps(payload)),
        )
    return ids


def events(conn: psycopg.Connection[Any], investigation_id: uuid.UUID) -> list[dict[str, Any]]:
    with conn.transaction(), conn.cursor() as cur:
        cur.execute("SELECT * FROM incident_events WHERE investigation_id = %s ORDER BY sequence", (investigation_id,))
        return list(cur.fetchall())


def one(conn: psycopg.Connection[Any], sql: str, *params: Any) -> dict[str, Any]:
    with conn.transaction(), conn.cursor() as cur:
        cur.execute(sql, params)
        row = cur.fetchone()
        assert row is not None, sql
        return row


def insert_logs(conn: psycopg.Connection[Any], project_id: uuid.UUID, records: list[dict[str, Any]],
                origin: str = "Demo") -> list[uuid.UUID]:
    """
    Insert log records the way the API's ingestion endpoint stores them, in one transaction. Test data only.

    Each record needs `at` (logged_at, timezone-aware), `service` and `message`. Optional keys: `level` (stored
    LogSeverity name, default "Error"), `request_id`, `origin` (overrides the `origin` argument for that record),
    `ingested_at` (timezone-aware; default the transaction's now(), so one call shares one ingestion time) and `id`.
    Returns the record ids in input order.
    """
    ids: list[uuid.UUID] = []
    with conn.transaction(), conn.cursor() as cur:
        for i, r in enumerate(records):
            record_id = r.get("id") or uuid.uuid4()
            cur.execute(
                """INSERT INTO log_records (id, project_id, source, source_record_id, logged_at, level, service, message,
                                            request_id, trace_id, attributes, origin, ingested_at)
                   VALUES (%s, %s, 'test.jsonl', %s, %s, %s, %s, %s, %s, NULL, '{}'::jsonb, %s,
                           COALESCE(%s::timestamptz, now()))""",
                (record_id, project_id, f"t-{uuid.uuid4().hex[:8]}-{i}", r["at"], r.get("level", "Error"), r["service"],
                 r["message"], r.get("request_id"), r.get("origin", origin), r.get("ingested_at")),
            )
            ids.append(record_id)
    return ids


# ---------------------------------------------------------------------------------------------------------------------
# Log detection helpers (tests/test_detection.py). All data they write is test data in throwaway projects.
# Every read filters by project or incident, like the code under test.
# ---------------------------------------------------------------------------------------------------------------------

DETECTOR_WORKER = "test-detector"


def detection_limits(**overrides: Any) -> DetectionLimits:
    """
    Small, deterministic DetectionLimits for tests: 200 records per cycle, a 30-second time budget (never reached by
    test data, so the record cap and the open limit decide every stop), the required open limit of 10 and short
    leases and backoff. Pass any DetectionLimits field to override it, for example `max_records=7`.
    """
    values: dict[str, Any] = {"cycle_seconds": 60, "max_records": 200, "budget_seconds": 30.0, "max_new_incidents": 10,
                              "lease_seconds": 30, "backoff_base_seconds": 10, "backoff_max_seconds": 300}
    return DetectionLimits(**(values | overrides))


def seed_project(conn: psycopg.Connection[Any], *, origin: str = "Demo", services: tuple[str, ...] = (),
                 name: str = "detection test project") -> uuid.UUID:
    """Insert a project (origin "Live" or "Demo") and its registered services by exact name. Returns the project id."""
    project_id = uuid.uuid4()
    with conn.transaction(), conn.cursor() as cur:
        cur.execute("INSERT INTO projects (id, name, default_branch, origin, created_at) VALUES (%s, %s, 'main', %s, now())",
                    (project_id, name, origin))
        for service in services:
            cur.execute("INSERT INTO project_services (id, project_id, name) VALUES (%s, %s, %s)",
                        (uuid.uuid4(), project_id, service))
    return project_id


def seed_detection(conn: psycopg.Connection[Any], project_id: uuid.UUID, *, enabled: bool = True,
                   minimum_level: str = "Error", threshold: int = 10, window_minutes: int = 5, look_back_hours: int = 24,
                   cooldown_minutes: int = 30, look_back_until: datetime | None = None) -> dict[str, Any] | None:
    """
    Save detection settings the way `PUT /api/v1/projects/{id}/detection/settings` does, and return the project's
    detector_states row (None when the project has none).

    Upserts detection_settings with `updated_at = now()`. Only when this call turns detection from off (or no row)
    to on does it upsert detector_states like the API: look-back due, `look_back_until` = the moment of enabling
    (the database's now() unless given), state NotStarted, look-back cursor and counts cleared, `next_run_at = now()`.
    Records must therefore be inserted before this call to be look-back records and after it to be live records.
    Calling it again with `enabled=False` disables; calling it with `enabled=True` after that starts a new look-back.
    `minimum_level` is the stored name: "Warn", "Error" or "Fatal". Values are stored as given (no range check).
    """
    with conn.transaction(), conn.cursor() as cur:
        cur.execute("SELECT enabled FROM detection_settings WHERE project_id = %s", (project_id,))
        before = cur.fetchone()
        turned_on = enabled and (before is None or not before["enabled"])
        cur.execute(
            """
            INSERT INTO detection_settings (project_id, enabled, minimum_level, threshold, window_minutes, look_back_hours,
                                            cooldown_minutes, updated_at, updated_by)
            VALUES (%s, %s, %s, %s, %s, %s, %s, now(), NULL)
            ON CONFLICT (project_id) DO UPDATE SET
                enabled = EXCLUDED.enabled, minimum_level = EXCLUDED.minimum_level, threshold = EXCLUDED.threshold,
                window_minutes = EXCLUDED.window_minutes, look_back_hours = EXCLUDED.look_back_hours,
                cooldown_minutes = EXCLUDED.cooldown_minutes, updated_at = EXCLUDED.updated_at
            """,
            (project_id, enabled, minimum_level, threshold, window_minutes, look_back_hours, cooldown_minutes),
        )
        if turned_on:
            cur.execute(
                """
                INSERT INTO detector_states (project_id, next_run_at, look_back_state, look_back_due, look_back_until,
                    records_scanned_last, records_scanned_total, incidents_opened_last, incidents_opened_total,
                    bursts_linked_last, bursts_linked_total, bursts_limited_last, bursts_limited_total, pending,
                    look_back_scanned, look_back_opened)
                VALUES (%(project)s, now(), 'NotStarted', true, COALESCE(%(until)s::timestamptz, now()),
                        0, 0, 0, 0, 0, 0, 0, 0, false, 0, 0)
                ON CONFLICT (project_id) DO UPDATE SET
                    look_back_due = true, look_back_until = EXCLUDED.look_back_until, look_back_state = 'NotStarted',
                    look_back_from = NULL, look_back_cursor_logged_at = NULL, look_back_cursor_id = NULL,
                    look_back_scanned = 0, look_back_opened = 0, next_run_at = now()
                """,
                {"project": project_id, "until": look_back_until},
            )
        cur.execute("SELECT * FROM detector_states WHERE project_id = %s", (project_id,))
        return cur.fetchone()


def burst_records(service: str, message: str, start: datetime, count: int, *, level: str = "Error",
                  spacing: timedelta = timedelta(seconds=1), **extra: Any) -> list[dict[str, Any]]:
    """
    `count` record dicts for `insert_logs`, logged at `start`, `start + spacing`, ... with one service, message and
    level. `extra` keys (`origin`, `ingested_at`, `request_id`) are copied into every record.
    """
    return [{"at": start + spacing * i, "service": service, "message": message, "level": level, **extra}
            for i in range(count)]


def make_detection_due(conn: psycopg.Connection[Any], project_id: uuid.UUID) -> None:
    """
    Make the project's detector the next one `claim_next_detection` picks: move `next_run_at` to one second before
    both now() and every other project's `next_run_at`. `last_error_at` moves by the same amount, so the backoff
    the cycle derives from `next_run_at - last_error_at` is unchanged. The lease is not touched.
    """
    with conn.transaction(), conn.cursor() as cur:
        cur.execute(
            """
            WITH t AS (SELECT LEAST(now(), (SELECT min(next_run_at) FROM detector_states)) - interval '1 second' AS at)
            UPDATE detector_states s
            SET last_error_at = s.last_error_at - (s.next_run_at - t.at), next_run_at = t.at
            FROM t
            WHERE s.project_id = %s
            """,
            (project_id,),
        )


def run_detection_cycle(conn: psycopg.Connection[Any], project_id: uuid.UUID, *, limits: DetectionLimits | None = None,
                        worker_id: str = DETECTOR_WORKER) -> CycleResult | None:
    """
    Make the project due, claim it with `claim_next_detection` and run one `run_cycle` with `limits` (default
    `detection_limits()`). Returns None when nothing was claimed (for example detection is off, or the lease is held);
    fails the test if another project was claimed.
    """
    limits = limits or detection_limits()
    make_detection_due(conn, project_id)
    claimed = claim_next_detection(conn, worker_id, limits.lease_seconds)
    if claimed is None:
        return None
    assert claimed.project_id == project_id, f"claimed project {claimed.project_id}, expected {project_id}"
    return run_cycle(conn, claimed, worker_id, limits)


def run_detection_until_idle(conn: psycopg.Connection[Any], project_id: uuid.UUID, *,
                             limits: DetectionLimits | None = None, worker_id: str = DETECTOR_WORKER,
                             max_cycles: int = 100) -> list[CycleResult]:
    """
    Run cycles for the project until one completes with nothing pending, or a cycle is not "completed" (failed,
    stopped, lease lost) or nothing is claimed. Returns every cycle result in order; fails the test after
    `max_cycles` cycles that all left work pending.
    """
    results: list[CycleResult] = []
    for _ in range(max_cycles):
        result = run_detection_cycle(conn, project_id, limits=limits, worker_id=worker_id)
        if result is None:
            return results
        results.append(result)
        if result.status != "completed" or not result.pending:
            return results
    raise AssertionError(f"detection still pending after {max_cycles} cycles for project {project_id}")


def _all(conn: psycopg.Connection[Any], sql: str, *params: Any) -> list[dict[str, Any]]:
    with conn.transaction(), conn.cursor() as cur:
        cur.execute(sql, params)
        return list(cur.fetchall())


def detector_state(conn: psycopg.Connection[Any], project_id: uuid.UUID) -> dict[str, Any] | None:
    """The project's detector_states row, or None."""
    rows = _all(conn, "SELECT * FROM detector_states WHERE project_id = %s", project_id)
    return rows[0] if rows else None


def incidents_for(conn: psycopg.Connection[Any], project_id: uuid.UUID, *, source: str | None = None) -> list[dict[str, Any]]:
    """The project's incidents (all, or only one `source` such as "auto:logs"), oldest first."""
    return _all(conn,
                """SELECT * FROM incidents WHERE project_id = %s AND (%s::text IS NULL OR source = %s::text)
                   ORDER BY created_at, id""",
                project_id, source, source)


def detection_rows(conn: psycopg.Connection[Any], project_id: uuid.UUID) -> list[dict[str, Any]]:
    """
    The project's detection_records rows in (window_start, service, message_pattern) order. Each row has an extra
    key `log_record_ids`: the sorted ids of its detection_record_logs links.
    """
    rows = _all(conn,
                """SELECT r.*, COALESCE(array_agg(l.log_record_id ORDER BY l.log_record_id)
                                        FILTER (WHERE l.log_record_id IS NOT NULL), '{}') AS log_record_ids
                   FROM detection_records r LEFT JOIN detection_record_logs l ON l.detection_record_id = r.id
                   WHERE r.project_id = %s
                   GROUP BY r.id
                   ORDER BY r.window_start, r.service, r.message_pattern""",
                project_id)
    for row in rows:
        row["log_record_ids"] = list(row["log_record_ids"])
    return rows


def detection_links(conn: psycopg.Connection[Any], project_id: uuid.UUID) -> list[dict[str, Any]]:
    """
    The detection_record_logs rows of the project's detection records, with the linked log record's project as
    `log_project_id` (for isolation checks), ordered by detection record and log record id.
    """
    return _all(conn,
                """SELECT l.detection_record_id, l.log_record_id, lr.project_id AS log_project_id
                   FROM detection_record_logs l
                   JOIN detection_records r ON r.id = l.detection_record_id
                   JOIN log_records lr ON lr.id = l.log_record_id
                   WHERE r.project_id = %s
                   ORDER BY l.detection_record_id, l.log_record_id""",
                project_id)


def incident_events_for(conn: psycopg.Connection[Any], incident_id: uuid.UUID) -> list[dict[str, Any]]:
    """
    The incident's incident_events rows in sequence order, investigation-level and incident-level alike. Each row
    has an extra key `outbox_count`: the number of `incident_event.persisted` outbox rows for that event.
    """
    return _all(conn,
                """SELECT e.*, (SELECT count(*) FROM outbox_messages o
                                WHERE o.project_id = e.project_id AND o.type = 'incident_event.persisted'
                                  AND o.payload->>'eventId' = e.id::text) AS outbox_count
                   FROM incident_events e WHERE e.incident_id = %s
                   ORDER BY e.sequence""",
                incident_id)
