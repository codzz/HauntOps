"""
On a busy project the investigation keeps the log records most likely to matter when the window holds more than it can
read: the reported service first, then warnings and errors, then records closest to the start time. Test data only.
"""

from __future__ import annotations

from datetime import timedelta
from typing import Any

import psycopg
import pytest

from hauntops_worker import processor
from hauntops_worker.config import Settings
from hauntops_worker.jobs import claim_next
from hauntops_worker.processor import load_context, load_log_rows

from .conftest import insert_logs, seed_job


def test_the_reported_services_errors_survive_a_flood_of_other_logs(conn: psycopg.Connection[Any], settings: Settings,
                                                                      monkeypatch: pytest.MonkeyPatch) -> None:
    monkeypatch.setattr(processor, "MAX_LOG_RECORDS", 5)
    ids = seed_job(conn, services=("orders", "search"))
    with conn.transaction():
        conn.execute("UPDATE incidents SET service_id = (SELECT id FROM project_services WHERE project_id = %s AND name = 'orders') "
                     "WHERE id = %s", (ids["project"], ids["incident"]))
    job = claim_next(conn, settings.worker_id, settings.lease_seconds)
    assert job is not None
    ctx = load_context(conn, job, settings)
    start_at = ctx.triage_input.occurred_at
    assert start_at is not None
    noise = [{"at": start_at - timedelta(minutes=60) + timedelta(seconds=i), "service": "search", "level": "Info",
              "message": f"search ok {i} (test data)"} for i in range(30)]
    signal = [{"at": start_at + timedelta(minutes=50), "service": "orders", "level": "Error", "message": "checkout failed (test data)"},
              {"at": start_at + timedelta(minutes=51), "service": "orders", "level": "Error", "message": "checkout failed again (test data)"}]
    insert_logs(conn, ids["project"], noise + signal)

    rows, has_logs, truncated = load_log_rows(conn, ctx, start_at - timedelta(hours=2), start_at + timedelta(hours=1))
    assert has_logs and truncated
    assert len(rows) == 5
    assert {r.message for r in rows if r.service == "orders"} == {"checkout failed (test data)", "checkout failed again (test data)"}
    # Returned oldest first, as the log investigator expects.
    assert [r.logged_at for r in rows] == sorted(r.logged_at for r in rows)


def test_without_a_reported_service_warnings_and_records_near_the_start_win(conn: psycopg.Connection[Any], settings: Settings,
                                                                           monkeypatch: pytest.MonkeyPatch) -> None:
    monkeypatch.setattr(processor, "MAX_LOG_RECORDS", 3)
    ids = seed_job(conn)
    job = claim_next(conn, settings.worker_id, settings.lease_seconds)
    assert job is not None
    ctx = load_context(conn, job, settings)
    start_at = ctx.triage_input.occurred_at
    assert start_at is not None
    insert_logs(conn, ids["project"], [
        {"at": start_at - timedelta(minutes=110), "service": "a", "level": "Warn", "message": "early warning (test data)"},
        {"at": start_at - timedelta(minutes=100), "service": "a", "level": "Info", "message": "far info (test data)"},
        {"at": start_at + timedelta(seconds=30), "service": "a", "level": "Info", "message": "info at start (test data)"},
        {"at": start_at + timedelta(minutes=40), "service": "a", "level": "Error", "message": "later error (test data)"},
    ])
    rows, _, truncated = load_log_rows(conn, ctx, start_at - timedelta(hours=2), start_at + timedelta(hours=1))
    assert truncated
    assert [r.message for r in rows] == ["early warning (test data)", "info at start (test data)", "later error (test data)"]
