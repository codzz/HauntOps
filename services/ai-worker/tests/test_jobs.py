from __future__ import annotations

import threading
from typing import Any

import psycopg
from psycopg.rows import dict_row

from hauntops_worker.jobs import (
    ClaimedJob,
    backoff_seconds,
    claim_next,
    dead_letter_exhausted,
    mark_succeeded,
    record_failure,
    renew_lease,
)
from tests.conftest import events, one, seed_job


def test_concurrent_workers_claim_a_job_exactly_once(conn: psycopg.Connection[Any], database_url: str) -> None:
    ids = seed_job(conn)
    results: list[tuple[str, ClaimedJob | None]] = []
    barrier = threading.Barrier(8)
    lock = threading.Lock()

    def worker(n: int) -> None:
        name = f"worker-{n}"
        with psycopg.connect(database_url, row_factory=dict_row) as c:
            barrier.wait()
            job = claim_next(c, name, 30)
            with lock:
                results.append((name, job))

    threads = [threading.Thread(target=worker, args=(i,)) for i in range(8)]
    for t in threads:
        t.start()
    for t in threads:
        t.join()

    winners = [(name, job) for name, job in results if job is not None]
    assert len(results) == 8
    assert len(winners) == 1
    winner_name, winner_job = winners[0]
    assert winner_job is not None and winner_job.id == ids["job"]
    row = one(conn, "SELECT status, attempts, locked_by FROM investigation_jobs WHERE id = %s", ids["job"])
    assert row["status"] == "Running"
    assert row["attempts"] == 1
    assert row["locked_by"] == winner_name


def test_workers_claim_different_jobs(conn: psycopg.Connection[Any]) -> None:
    jobs = {seed_job(conn)["job"] for _ in range(3)}
    claimed = {claim_next(conn, f"w{i}", 30).id for i in range(3)}  # type: ignore[union-attr]
    assert claimed == jobs
    assert claim_next(conn, "w4", 30) is None


def test_jobs_not_yet_due_are_not_claimed(conn: psycopg.Connection[Any]) -> None:
    ids = seed_job(conn)
    with conn.transaction():
        conn.execute("UPDATE investigation_jobs SET available_at = now() + interval '1 hour' WHERE id = %s", (ids["job"],))
    assert claim_next(conn, "w", 30) is None


def test_an_expired_lease_is_reclaimed_by_another_worker(conn: psycopg.Connection[Any]) -> None:
    ids = seed_job(conn)
    first = claim_next(conn, "crashed-worker", 30)
    assert first is not None
    with conn.transaction():
        conn.execute("UPDATE investigation_jobs SET lease_expires_at = now() - interval '1 second' WHERE id = %s", (ids["job"],))
    second = claim_next(conn, "healthy-worker", 30)
    assert second is not None and second.id == ids["job"] and second.attempts == 2
    # The crashed worker can no longer renew or finish the job.
    assert renew_lease(conn, ids["job"], "crashed-worker", 30) is False
    with conn.transaction(), conn.cursor() as cur:
        assert mark_succeeded(cur, first, "crashed-worker") is False
    assert one(conn, "SELECT locked_by FROM investigation_jobs WHERE id = %s", ids["job"])["locked_by"] == "healthy-worker"


def test_retryable_failure_requeues_with_exponential_backoff(conn: psycopg.Connection[Any]) -> None:
    ids = seed_job(conn)
    job = claim_next(conn, "w", 30)
    assert job is not None
    outcome = record_failure(conn, job, "w", "temporary problem password=hunter2", retryable=True, backoff_base=10, backoff_max=300)
    assert outcome == "retry"
    row = one(conn, "SELECT status, locked_by, last_error, available_at > now() + interval '5 seconds' AS later FROM investigation_jobs WHERE id = %s", ids["job"])
    assert row["status"] == "Queued" and row["locked_by"] is None and row["later"]
    assert "hunter2" not in row["last_error"]  # errors are redacted before they are stored
    assert [e["type"] for e in events(conn, ids["investigation"])] == ["investigation.retry_scheduled"]
    assert backoff_seconds(1, 10, 300) == 10 and backoff_seconds(3, 10, 300) == 40 and backoff_seconds(10, 10, 300) == 300


def test_final_failure_dead_letters_the_job_and_fails_the_investigation(conn: psycopg.Connection[Any]) -> None:
    ids = seed_job(conn, max_attempts=1)
    job = claim_next(conn, "w", 30)
    assert job is not None
    assert record_failure(conn, job, "w", "still broken", retryable=True, backoff_base=10, backoff_max=300) == "dead_lettered"
    assert one(conn, "SELECT status FROM investigation_jobs WHERE id = %s", ids["job"])["status"] == "DeadLettered"
    assert one(conn, "SELECT status FROM investigations WHERE id = %s", ids["investigation"])["status"] == "Failed"
    assert one(conn, "SELECT status FROM incidents WHERE id = %s", ids["incident"])["status"] == "Open"
    evs = events(conn, ids["investigation"])
    assert [e["type"] for e in evs] == ["investigation.failed"]
    # Every event has its outbox row so the API broadcasts it.
    assert one(conn, "SELECT count(*) AS n FROM outbox_messages WHERE payload->>'eventId' = %s", str(evs[0]["id"]))["n"] == 1


def test_crashed_final_attempt_is_dead_lettered_by_the_sweep(conn: psycopg.Connection[Any]) -> None:
    ids = seed_job(conn, max_attempts=1)
    assert claim_next(conn, "crashed", 30) is not None
    with conn.transaction():
        conn.execute("UPDATE investigation_jobs SET lease_expires_at = now() - interval '1 second' WHERE id = %s", (ids["job"],))
    assert claim_next(conn, "other", 30) is None  # no attempts left, so it is not reclaimed
    assert dead_letter_exhausted(conn) == 1
    assert one(conn, "SELECT status FROM investigation_jobs WHERE id = %s", ids["job"])["status"] == "DeadLettered"
    assert one(conn, "SELECT status FROM investigations WHERE id = %s", ids["investigation"])["status"] == "Failed"


def test_an_operator_retried_job_is_processed_again(conn: psycopg.Connection[Any], settings: Any) -> None:
    from hauntops_worker.models import ReplayProvider
    from hauntops_worker.processor import process_job

    ids = seed_job(conn, max_attempts=1)
    job = claim_next(conn, "w", 30)
    assert job is not None
    assert record_failure(conn, job, "w", "boom", retryable=True, backoff_base=10, backoff_max=300) == "dead_lettered"

    # The state the API's admin retry endpoint leaves (see OperationsEndpoints.cs).
    with conn.transaction():
        conn.execute("UPDATE investigation_jobs SET status = 'Queued', attempts = 0, available_at = now(), locked_by = NULL, "
                     "lease_expires_at = NULL WHERE id = %s", (ids["job"],))
        conn.execute("UPDATE investigations SET status = 'Queued', completed_at = NULL WHERE id = %s", (ids["investigation"],))

    retried = claim_next(conn, settings.worker_id, settings.lease_seconds)
    assert retried is not None and retried.id == ids["job"] and retried.attempts == 1
    assert process_job(conn, retried, ReplayProvider(settings.recordings_dir), settings) == "succeeded"
    assert one(conn, "SELECT status FROM investigations WHERE id = %s", ids["investigation"])["status"] == "Completed"
    types = [e["type"] for e in events(conn, ids["investigation"])]
    assert types[0] == "investigation.failed" and types[-1] == "investigation.completed"
