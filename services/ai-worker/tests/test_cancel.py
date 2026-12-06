"""
A cancelled investigation (POST /api/v1/investigations/{id}/cancel) stops the worker at its next step and keeps the
cancelled state: the API takes the job's lease, and every worker write checks it. Test data only.
"""

from __future__ import annotations

from typing import Any

import psycopg

from hauntops_worker.config import Settings
from hauntops_worker.jobs import claim_next
from hauntops_worker.models import ReplayProvider
from hauntops_worker.processor import process_job

from .conftest import one, seed_job


def _cancel_like_the_api(conn: psycopg.Connection[Any], ids: dict[str, Any]) -> None:
    with conn.transaction():
        conn.execute("""UPDATE investigation_jobs SET status = 'Failed', locked_by = NULL, lease_expires_at = NULL,
                        last_error = 'Cancelled by owner@example.test.' WHERE id = %s""", (ids["job"],))
        conn.execute("UPDATE investigations SET status = 'Failed', completed_at = now() WHERE id = %s", (ids["investigation"],))


def test_a_job_cancelled_after_it_was_claimed_stops_without_overwriting_the_cancellation(conn: psycopg.Connection[Any],
                                                                                         settings: Settings) -> None:
    ids = seed_job(conn)
    job = claim_next(conn, settings.worker_id, settings.lease_seconds)
    assert job is not None
    _cancel_like_the_api(conn, ids)

    assert process_job(conn, job, ReplayProvider(settings.recordings_dir), settings) == "lease_lost"
    assert one(conn, "SELECT status FROM investigations WHERE id = %s", ids["investigation"])["status"] == "Failed"
    assert one(conn, "SELECT status FROM investigation_jobs WHERE id = %s", ids["job"])["status"] == "Failed"
    started = one(conn, "SELECT count(*) AS n FROM incident_events WHERE investigation_id = %s AND type = 'investigation.completed'",
                  ids["investigation"])
    assert started["n"] == 0


def test_a_cancelled_job_is_never_claimed(conn: psycopg.Connection[Any], settings: Settings) -> None:
    ids = seed_job(conn)
    _cancel_like_the_api(conn, ids)
    assert claim_next(conn, settings.worker_id, settings.lease_seconds) is None
