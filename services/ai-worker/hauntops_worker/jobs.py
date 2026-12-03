"""
Job queue operations on investigation_jobs.

Claiming uses FOR UPDATE SKIP LOCKED so concurrent workers never take the same job. Every state change
after a claim checks locked_by, so a worker that lost its lease cannot overwrite another worker's result.
"""

from __future__ import annotations

import json
import uuid
from dataclasses import dataclass
from typing import Any

import psycopg

from hauntops_worker.db import append_event
from hauntops_worker.safety import redact, truncate


@dataclass(frozen=True)
class ClaimedJob:
    id: uuid.UUID
    project_id: uuid.UUID
    investigation_id: uuid.UUID
    attempts: int
    max_attempts: int
    payload: dict[str, Any]


def claim_next(conn: psycopg.Connection[Any], worker_id: str, lease_seconds: int) -> ClaimedJob | None:
    """Claim one available job: queued and due, or running with an expired lease and attempts left."""
    with conn.transaction(), conn.cursor() as cur:
        cur.execute(
            """
            WITH next AS (
                SELECT id FROM investigation_jobs
                WHERE attempts < max_attempts
                  AND ((status = 'Queued' AND available_at <= now())
                    OR (status = 'Running' AND lease_expires_at < now()))
                ORDER BY available_at, created_at
                FOR UPDATE SKIP LOCKED
                LIMIT 1
            )
            UPDATE investigation_jobs j
            SET status = 'Running', attempts = j.attempts + 1, locked_by = %(worker)s,
                lease_expires_at = now() + make_interval(secs => %(lease)s), updated_at = now()
            FROM next
            WHERE j.id = next.id
            RETURNING j.id, j.project_id, j.investigation_id, j.attempts, j.max_attempts, j.payload
            """,
            {"worker": worker_id, "lease": lease_seconds},
        )
        row = cur.fetchone()
    if row is None:
        return None
    payload = row["payload"] if isinstance(row["payload"], dict) else json.loads(row["payload"])
    return ClaimedJob(row["id"], row["project_id"], row["investigation_id"], row["attempts"], row["max_attempts"], payload)


def renew_lease(conn: psycopg.Connection[Any], job_id: uuid.UUID, worker_id: str, lease_seconds: int) -> bool:
    with conn.transaction(), conn.cursor() as cur:
        cur.execute(
            """
            UPDATE investigation_jobs
            SET lease_expires_at = now() + make_interval(secs => %s), updated_at = now()
            WHERE id = %s AND locked_by = %s AND status = 'Running'
            """,
            (lease_seconds, job_id, worker_id),
        )
        return cur.rowcount == 1


def mark_succeeded(cur: psycopg.Cursor[Any], job: ClaimedJob, worker_id: str) -> bool:
    """Mark the job done inside the caller's transaction. False means the lease was lost."""
    cur.execute(
        """
        UPDATE investigation_jobs
        SET status = 'Succeeded', locked_by = NULL, lease_expires_at = NULL, last_error = NULL, updated_at = now()
        WHERE id = %s AND locked_by = %s AND status = 'Running'
        """,
        (job.id, worker_id),
    )
    return cur.rowcount == 1


def backoff_seconds(attempts: int, base: int, maximum: int) -> int:
    return int(min(maximum, base * (2 ** max(0, attempts - 1))))


def record_failure(
    conn: psycopg.Connection[Any],
    job: ClaimedJob,
    worker_id: str,
    error: str,
    *,
    retryable: bool,
    backoff_base: int,
    backoff_max: int,
) -> str:
    """
    Retry with exponential backoff while attempts remain, otherwise dead-letter the job and fail the
    investigation. Returns "retry", "dead_lettered" or "lease_lost".
    """
    message = truncate(redact(error), 1000)
    with conn.transaction(), conn.cursor() as cur:
        if retryable and job.attempts < job.max_attempts:
            delay = backoff_seconds(job.attempts, backoff_base, backoff_max)
            cur.execute(
                """
                UPDATE investigation_jobs
                SET status = 'Queued', locked_by = NULL, lease_expires_at = NULL, last_error = %s,
                    available_at = now() + make_interval(secs => %s), updated_at = now()
                WHERE id = %s AND locked_by = %s AND status = 'Running'
                """,
                (message, delay, job.id, worker_id),
            )
            if cur.rowcount != 1:
                return "lease_lost"
            _event_for_investigation(cur, job.investigation_id, "investigation.retry_scheduled",
                                     {"attempt": job.attempts, "maxAttempts": job.max_attempts,
                                      "retryInSeconds": delay, "error": message})
            return "retry"

        cur.execute(
            """
            UPDATE investigation_jobs
            SET status = 'DeadLettered', locked_by = NULL, lease_expires_at = NULL, last_error = %s, updated_at = now()
            WHERE id = %s AND locked_by = %s AND status = 'Running'
            """,
            (message, job.id, worker_id),
        )
        if cur.rowcount != 1:
            return "lease_lost"
        _fail_investigation(cur, job.investigation_id, job.attempts, job.max_attempts, message)
        return "dead_lettered"


def dead_letter_exhausted(conn: psycopg.Connection[Any]) -> int:
    """Dead-letter running jobs whose lease expired after their last allowed attempt (for example, a crashed worker)."""
    with conn.transaction(), conn.cursor() as cur:
        cur.execute(
            """
            UPDATE investigation_jobs
            SET status = 'DeadLettered', locked_by = NULL, lease_expires_at = NULL, updated_at = now(),
                last_error = COALESCE(last_error, 'Worker stopped responding during the final attempt (lease expired).')
            WHERE id IN (
                SELECT id FROM investigation_jobs
                WHERE status = 'Running' AND lease_expires_at < now() AND attempts >= max_attempts
                FOR UPDATE SKIP LOCKED)
            RETURNING investigation_id, attempts, max_attempts, last_error
            """
        )
        rows = cur.fetchall()
        for row in rows:
            _fail_investigation(cur, row["investigation_id"], row["attempts"], row["max_attempts"], row["last_error"])
        return len(rows)


def _fail_investigation(cur: psycopg.Cursor[Any], investigation_id: uuid.UUID, attempts: int, max_attempts: int, error: str) -> None:
    cur.execute(
        "UPDATE investigations SET status = 'Failed', completed_at = now() WHERE id = %s AND status IN ('Queued', 'Running')",
        (investigation_id,),
    )
    cur.execute(
        "UPDATE incidents SET status = 'Open' WHERE id = (SELECT incident_id FROM investigations WHERE id = %s) AND status = 'Investigating'",
        (investigation_id,),
    )
    _event_for_investigation(cur, investigation_id, "investigation.failed",
                             {"attempts": attempts, "maxAttempts": max_attempts, "error": error})


def _event_for_investigation(cur: psycopg.Cursor[Any], investigation_id: uuid.UUID, event_type: str, payload: dict[str, Any]) -> None:
    cur.execute("SELECT project_id, incident_id FROM investigations WHERE id = %s", (investigation_id,))
    inv = cur.fetchone()
    if inv is None:
        return
    append_event(cur, project_id=inv["project_id"], incident_id=inv["incident_id"], investigation_id=investigation_id,
                 event_type=event_type, payload=payload, origin="Live")
