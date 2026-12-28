"""A renamed service still answers to its old name in log detection. Test data only."""

from __future__ import annotations

from datetime import UTC, datetime, timedelta
from typing import Any

import psycopg

from hauntops_worker.detection import window_start
from tests.conftest import incidents_for, insert_logs, run_detection_until_idle, seed_detection, seed_project


def _rename(conn: psycopg.Connection[Any], project_id: Any, old: str, new: str) -> Any:
    with conn.transaction(), conn.cursor() as cur:
        cur.execute("UPDATE project_services SET name = %s, previous_names = ARRAY[%s] WHERE project_id = %s AND name = %s RETURNING id",
                    (new, old, project_id, old))
        return cur.fetchone()["id"]  # type: ignore[index]


def _burst(service: str, count: int = 12) -> list[dict[str, Any]]:
    # The last complete 5-minute window: records just before now could fall on both sides of a window boundary.
    start = window_start(datetime.now(UTC), 5) - timedelta(minutes=4)
    return [{"at": start + timedelta(seconds=i), "service": service, "message": f"Payment declined for order {i} (test data)",
             "level": "Error"} for i in range(count)]


def test_logs_under_an_old_service_name_link_the_incident_to_the_renamed_service(conn: psycopg.Connection[Any]) -> None:
    project_id = seed_project(conn, origin="Live", services=("billing",), name="renamed service")
    payments = _rename(conn, project_id, "billing", "payments")
    seed_detection(conn, project_id, threshold=10, window_minutes=5, look_back_hours=0)

    insert_logs(conn, project_id, _burst("billing"), origin="Live")
    results = run_detection_until_idle(conn, project_id)

    assert sum(r.incidents_opened for r in results) == 1, results
    (incident,) = incidents_for(conn, project_id)
    assert incident["service_id"] == payments


def test_a_current_name_wins_over_another_services_old_name(conn: psycopg.Connection[Any]) -> None:
    project_id = seed_project(conn, origin="Live", services=("billing", "ledger"), name="name taken over")
    _rename(conn, project_id, "billing", "payments")  # payments used to be billing
    with conn.transaction(), conn.cursor() as cur:
        cur.execute("UPDATE project_services SET name = 'billing' WHERE project_id = %s AND name = 'ledger' RETURNING id", (project_id,))
        billing = cur.fetchone()["id"]  # type: ignore[index]
    seed_detection(conn, project_id, threshold=10, window_minutes=5, look_back_hours=0)

    insert_logs(conn, project_id, _burst("billing"), origin="Live")
    run_detection_until_idle(conn, project_id)

    (incident,) = incidents_for(conn, project_id)
    assert incident["service_id"] == billing
