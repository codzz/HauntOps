"""Records an investigation pulled from Loki, Elastic or Azure Monitor never open or link a detection incident. Test data only."""

from __future__ import annotations

from datetime import UTC, datetime, timedelta
from typing import Any

import psycopg

from tests.conftest import (
    detection_rows,
    incidents_for,
    insert_logs,
    run_detection_until_idle,
    seed_detection,
    seed_project,
)


def _burst(count: int = 50) -> list[dict[str, Any]]:
    start = datetime.now(UTC).replace(microsecond=0) - timedelta(seconds=60)
    return [{"at": start + timedelta(seconds=i), "service": "checkout", "message": f"Payment declined for order {i} (test data)",
             "level": "Error"} for i in range(count)]


def _mark_pulled(conn: psycopg.Connection[Any], project_id: Any) -> None:
    with conn.transaction(), conn.cursor() as cur:
        cur.execute("UPDATE log_records SET pulled = true, source = 'loki' WHERE project_id = %s", (project_id,))


def test_pulled_records_never_open_an_incident_live(conn: psycopg.Connection[Any]) -> None:
    project_id = seed_project(conn, origin="Live", services=("checkout",), name="pulled live")
    seed_detection(conn, project_id, threshold=10, window_minutes=5, look_back_hours=0)
    insert_logs(conn, project_id, _burst(), origin="Live")
    _mark_pulled(conn, project_id)

    run_detection_until_idle(conn, project_id)

    assert incidents_for(conn, project_id) == []
    assert detection_rows(conn, project_id) == []


def test_pulled_records_never_open_an_incident_in_look_back(conn: psycopg.Connection[Any]) -> None:
    project_id = seed_project(conn, origin="Live", services=("checkout",), name="pulled look-back")
    insert_logs(conn, project_id, _burst(), origin="Live")
    _mark_pulled(conn, project_id)
    seed_detection(conn, project_id, threshold=10, window_minutes=5, look_back_hours=24)

    run_detection_until_idle(conn, project_id)

    assert incidents_for(conn, project_id) == []
    assert detection_rows(conn, project_id) == []
