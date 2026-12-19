"""Work that takes longer than a lease or the job's time limit: it must not be redone or thrown away."""

from __future__ import annotations

import threading
import time
from typing import Any

import psycopg
import pytest

from hauntops_worker import main, processor
from hauntops_worker.config import Settings
from hauntops_worker.discovery import claim_next_discovery
from hauntops_worker.jobs import claim_next
from hauntops_worker.models import ReplayProvider
from tests.conftest import one, seed_job, seed_project


def test_a_slow_discovery_keeps_its_lease_so_no_other_worker_claims_it(
        conn: psycopg.Connection[Any], settings: Settings, monkeypatch: pytest.MonkeyPatch) -> None:
    short = settings.model_copy(update={"lease_seconds": 5, "heartbeat_interval_seconds": 0.5})
    project = seed_project(conn)
    with conn.transaction(), conn.cursor() as cur:
        cur.execute("""INSERT INTO project_discovery_records (id, project_id, status, attempts, created_at)
                       VALUES (gen_random_uuid(), %s, 'Queued', 0, now())""", (project,))
    record = claim_next_discovery(conn, short.worker_id, short.lease_seconds)
    assert record is not None

    release = threading.Event()

    def slow_discovery(*_: Any) -> str:
        release.wait(7)  # longer than the lease
        return "completed"

    monkeypatch.setattr(main, "process_discovery", slow_discovery)
    worker = threading.Thread(target=main.run_discovery, args=(conn, record, short, None))
    worker.start()
    try:
        time.sleep(6.5)
        with psycopg.connect(short.database_url.get_secret_value(), row_factory=psycopg.rows.dict_row) as other:
            assert claim_next_discovery(other, "second-worker", short.lease_seconds) is None
    finally:
        release.set()
        worker.join(timeout=10)


def test_an_investigation_that_runs_out_of_time_still_gets_its_analysis_and_report(
        conn: psycopg.Connection[Any], settings: Settings, monkeypatch: pytest.MonkeyPatch) -> None:
    ids = seed_job(conn)
    offset = [0.0]
    real_monotonic = time.monotonic
    monkeypatch.setattr(processor.time, "monotonic", lambda: real_monotonic() + offset[0])
    real_tests = processor.run_tests

    def tests_that_use_up_the_time_limit(*args: Any, **kwargs: Any) -> Any:
        result = real_tests(*args, **kwargs)
        offset[0] = settings.job_timeout_seconds + 1
        return result

    monkeypatch.setattr(processor, "run_tests", tests_that_use_up_the_time_limit)
    job = claim_next(conn, settings.worker_id, settings.lease_seconds)
    assert job is not None

    assert processor.process_job(conn, job, ReplayProvider(settings.recordings_dir), settings) == "succeeded"
    assert one(conn, "SELECT count(*) AS n FROM incident_reports WHERE investigation_id = %s", ids["investigation"])["n"] == 1
