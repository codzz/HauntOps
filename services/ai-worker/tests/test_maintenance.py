"""Housekeeping: old live-update messages and old non-demo log records are deleted; recent and demo data stay. Test data only."""

from __future__ import annotations

import uuid
from datetime import UTC, datetime, timedelta
from typing import Any

import psycopg

from hauntops_worker.maintenance import OUTBOX_MAX_ATTEMPTS, run_maintenance

from .conftest import insert_logs, one, seed_project


def _outbox(conn: psycopg.Connection[Any], *, published_hours_ago: float | None, attempts: int = 1) -> uuid.UUID:
    message_id = uuid.uuid4()
    published = None if published_hours_ago is None else datetime.now(UTC) - timedelta(hours=published_hours_ago)
    with conn.transaction():
        conn.execute("INSERT INTO outbox_messages (id, project_id, type, payload, created_at, published_at, attempts) "
                     "VALUES (%s, NULL, 'investigation.event', '{}'::jsonb, now(), %s, %s)", (message_id, published, attempts))
    return message_id


def test_published_messages_older_than_a_day_are_deleted_and_undeliverable_ones_counted(conn: psycopg.Connection[Any]) -> None:
    old = _outbox(conn, published_hours_ago=30)
    recent = _outbox(conn, published_hours_ago=1)
    pending = _outbox(conn, published_hours_ago=None)
    stuck = _outbox(conn, published_hours_ago=None, attempts=OUTBOX_MAX_ATTEMPTS)

    result = run_maintenance(conn, log_retention_days=0)
    remaining = {r["id"] for r in conn.execute("SELECT id FROM outbox_messages").fetchall()}
    assert old not in remaining and {recent, pending, stuck} <= remaining
    assert result.outbox_undeliverable >= 1


def test_old_live_logs_are_deleted_but_recent_and_demo_logs_stay(conn: psycopg.Connection[Any]) -> None:
    project = seed_project(conn, origin="Live", services=("api",))
    now = datetime.now(UTC)
    old_live, recent_live = insert_logs(conn, project, [
        {"at": now - timedelta(days=40), "service": "api", "message": "old (test data)", "ingested_at": now - timedelta(days=40)},
        {"at": now - timedelta(days=1), "service": "api", "message": "recent (test data)", "ingested_at": now - timedelta(days=1)},
    ], origin="Live")
    (old_demo,) = insert_logs(conn, project, [
        {"at": now - timedelta(days=40), "service": "api", "message": "demo (test data)", "ingested_at": now - timedelta(days=40)},
    ], origin="Demo")

    result = run_maintenance(conn, log_retention_days=30)
    assert result.logs_deleted == 1
    left = {r["id"] for r in conn.execute("SELECT id FROM log_records WHERE project_id = %s", (project,)).fetchall()}
    assert left == {recent_live, old_demo}
    assert old_live not in left


def test_zero_days_keeps_every_log(conn: psycopg.Connection[Any]) -> None:
    project = seed_project(conn, origin="Live", services=("api",))
    old = datetime.now(UTC) - timedelta(days=4000)
    insert_logs(conn, project, [{"at": datetime.now(UTC), "service": "api", "message": "kept (test data)", "ingested_at": old}], origin="Live")
    assert run_maintenance(conn, log_retention_days=0).logs_deleted == 0
    assert one(conn, "SELECT count(*) AS n FROM log_records WHERE project_id = %s", project)["n"] == 1
