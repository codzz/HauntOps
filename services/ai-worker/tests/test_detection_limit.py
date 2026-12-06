"""
Property 10: the per-cycle open limit is respected.

For 0 to 25 qualifying bursts in one cycle, the detector opens min(n, 10) incidents and stores every other burst as a
detection record with outcome NotOpenedLimit and no incident; the status counts those bursts in bursts_limited_last.
All data is test data in throwaway projects.

**Validates: Requirements 4.6**
"""

from __future__ import annotations

from datetime import UTC, datetime, timedelta
from typing import Any

import psycopg
import pytest

from .conftest import (
    burst_records,
    detection_rows,
    detector_state,
    incidents_for,
    insert_logs,
    run_detection_cycle,
    seed_detection,
    seed_project,
)

THRESHOLD = 3
OPEN_LIMIT = 10


def _name(i: int) -> str:
    """A distinct word per burst. Letters g to p only, so the log investigator's normalisation (which replaces numbers
    and hex-looking tokens) keeps every burst's message pattern distinct."""
    return "".join("ghijklmnop"[int(d)] for d in f"{i:03d}")


@pytest.mark.parametrize("bursts", [0, 1, 9, 10, 11, 25])
def test_at_most_ten_incidents_open_per_cycle_and_the_rest_are_recorded_as_limited(
        conn: psycopg.Connection[dict[str, Any]], bursts: int) -> None:
    project_id = seed_project(conn, origin="Live", services=("orders",))
    # Look-back 0: only records stored after enabling are scanned, so one cycle sees exactly these bursts.
    seed_detection(conn, project_id, threshold=THRESHOLD, look_back_hours=0)
    start = datetime.now(UTC).replace(second=0, microsecond=0) - timedelta(minutes=2)
    records = [r for i in range(bursts)
               for r in burst_records("orders", f"checkout step {_name(i)} failed (test data)", start, THRESHOLD)]
    if records:
        insert_logs(conn, project_id, records, origin="Live")

    result = run_detection_cycle(conn, project_id)
    assert result is not None and result.status == "completed", result

    opened = min(bursts, OPEN_LIMIT)
    rows = detection_rows(conn, project_id)
    assert len(incidents_for(conn, project_id, source="auto:logs")) == opened
    assert len(rows) == bursts, f"{bursts} bursts, {len(rows)} detection records"
    limited = [r for r in rows if r["outcome"] == "NotOpenedLimit"]
    assert len(limited) == bursts - opened
    assert all(r["incident_id"] is None for r in limited)
    assert all(r["incident_id"] is not None for r in rows if r["outcome"] == "Opened")
    state = detector_state(conn, project_id)
    assert state is not None
    assert state["incidents_opened_last"] == opened
    assert state["bursts_limited_last"] == bursts - opened
