"""
Test runner stage against a fake sandbox. The fake inspects the archive it receives, so the test proves the worker
sends the right commit for each role. The real sandbox is exercised by services/sandbox/tests and the Compose e2e.
Fixture repositories are DEMO DATA.
"""

from __future__ import annotations

import base64
import io
import json
import tarfile
import time
from datetime import UTC, datetime
from pathlib import Path
from typing import Any

import httpx
import jsonschema
import psycopg

from hauntops_worker.config import Settings
from hauntops_worker.jobs import claim_next
from hauntops_worker.models import ReplayProvider
from hauntops_worker.processor import process_job
from hauntops_worker.sandbox_client import SandboxClient

from .conftest import CONTRACTS, FIXTURE_HEADS, one
from .test_code_investigator import investigate_fixture

SCHEMA = json.loads((CONTRACTS / "test-runner-output.schema.json").read_text(encoding="utf-8"))
RESULT_SCHEMA = json.loads((CONTRACTS / "sandbox-run-result.schema.json").read_text(encoding="utf-8"))
REQUEST_SCHEMA = json.loads((CONTRACTS / "sandbox-run-request.schema.json").read_text(encoding="utf-8"))


def fake_sandbox(requests: list[dict[str, Any]], *, fail_marker: str, status_code: int = 200, delay: float = 0.0) -> httpx.MockTransport:
    def handler(request: httpx.Request) -> httpx.Response:
        started = time.monotonic()
        time.sleep(delay)
        body = json.loads(request.content)
        jsonschema.validate(body, REQUEST_SCHEMA)
        with tarfile.open(fileobj=io.BytesIO(base64.b64decode(body["archive"])), mode="r:gz") as tar:
            text = "".join(tar.extractfile(m).read().decode("utf-8", "replace")  # type: ignore[union-attr]
                           for m in tar.getmembers() if m.isfile())
        requests.append({"runner": body["runner"], "target": body["target"], "broken": fail_marker in text,
                         "started": started, "finished": time.monotonic()})
        failed = fail_marker in text
        result = {
            "schemaVersion": 1, "runId": body["runId"], "status": "failed" if failed else "passed", "exitCode": 1 if failed else 0,
            "durationMs": 1500, "tests": {"passed": 1 if failed else 3, "failed": 2 if failed else 0, "skipped": 0, "total": 3},
            "failedTests": ["tests/test_reservations.py::test_item_without_warehouse"] if failed else [],
            "outputTail": "FAILED tests/test_reservations.py::test_item_without_warehouse (fake sandbox, test data)",
            "limitations": ["Fake sandbox used by the worker tests."],
        }
        jsonschema.validate(result, RESULT_SCHEMA)
        return httpx.Response(status_code, json=result)

    return httpx.MockTransport(handler)


def with_sandbox(settings: Settings, monkeypatch: Any, transport: httpx.MockTransport) -> Settings:
    original = SandboxClient.__init__

    def init(self: SandboxClient, base_url: str, timeout_seconds: float, transport_: Any = None) -> None:
        original(self, base_url, timeout_seconds, transport)

    monkeypatch.setattr(SandboxClient, "__init__", init)
    return Settings.model_validate({**settings.model_dump(), "database_url": settings.database_url.get_secret_value(),
                                    "sandbox_url": "http://sandbox.test:8090"})


def test_tests_fail_at_the_suspect_commit_and_pass_at_its_parent(
    conn: psycopg.Connection[Any], settings: Settings, repos_root: Path, monkeypatch: Any,
) -> None:
    requests: list[dict[str, Any]] = []
    configured = with_sandbox(settings, monkeypatch, fake_sandbox(requests, fail_marker='item["warehouse"]'))
    result = investigate_fixture(conn, configured, repos_root, "inventory-service", datetime(2026, 2, 6, 14, 30, tzinfo=UTC),
                                 "2026-02-06T14:00:00", "2026-02-06T15:00:00")
    run = one(conn, "SELECT status, output FROM agent_runs WHERE investigation_id = %s AND agent_name = 'test_runner'",
              result["ids"]["investigation"])
    output = run["output"]
    jsonschema.validate(output, SCHEMA)
    assert run["status"] == "Completed"
    assert output["suspectCommit"] == FIXTURE_HEADS["inventory-service"]
    assert [r["runner"] for r in requests] == ["pytest", "pytest"]
    assert sorted(r["broken"] for r in requests) == [False, True]  # the suspect commit is broken, its parent is not
    assert "fail at the suspect commit" in output["findings"][0] and "does not prove" in output["findings"][0]

    with conn.transaction(), conn.cursor() as cur:
        cur.execute("SELECT role, status, commit_sha, origin, failed FROM test_runs WHERE investigation_id = %s ORDER BY created_at",
                    (result["ids"]["investigation"],))
        rows = cur.fetchall()
    assert [(r["role"], r["status"]) for r in rows] == [("suspect", "Failed"), ("parent", "Passed")]
    assert rows[0]["commit_sha"] == FIXTURE_HEADS["inventory-service"] and all(r["origin"] == "Demo" for r in rows)

    evidence = one(conn, "SELECT * FROM evidence WHERE investigation_id = %s AND type = 'Reproduction'", result["ids"]["investigation"])
    assert evidence["title"].startswith("Tests fail at") and float(evidence["reliability"]) == 0.95
    assert evidence["metadata"]["outcome"] == "reproduced"
    assert evidence["metadata"]["newlyFailing"] == ["tests/test_reservations.py::test_item_without_warehouse"]


def test_without_a_configured_sandbox_nothing_runs_and_the_stage_says_so(
    conn: psycopg.Connection[Any], settings: Settings, repos_root: Path,
) -> None:
    result = investigate_fixture(conn, settings, repos_root, "inventory-service", datetime(2026, 2, 6, 14, 30, tzinfo=UTC),
                                 "2026-02-06T14:00:00", "2026-02-06T15:00:00")
    run = one(conn, "SELECT status, output FROM agent_runs WHERE investigation_id = %s AND agent_name = 'test_runner'",
              result["ids"]["investigation"])
    assert run["status"] == "Unavailable"
    assert run["output"]["limitations"] == ["Not executed: HAUNTOPS_SANDBOX_URL is not set, so no test sandbox is available."]
    assert one(conn, "SELECT count(*) AS n FROM test_runs WHERE investigation_id = %s", result["ids"]["investigation"])["n"] == 0


def test_an_unreachable_sandbox_is_recorded_and_no_result_is_invented(
    conn: psycopg.Connection[Any], settings: Settings, repos_root: Path, monkeypatch: Any,
) -> None:
    requests: list[dict[str, Any]] = []
    configured = with_sandbox(settings, monkeypatch, fake_sandbox(requests, fail_marker="x", status_code=503))
    result = investigate_fixture(conn, configured, repos_root, "inventory-service", datetime(2026, 2, 6, 14, 30, tzinfo=UTC),
                                 "2026-02-06T14:00:00", "2026-02-06T15:00:00")
    run = one(conn, "SELECT status, output FROM agent_runs WHERE investigation_id = %s AND agent_name = 'test_runner'",
              result["ids"]["investigation"])
    assert run["status"] == "Failed" and run["output"]["evidenceIds"] == []
    assert any("HTTP 503" in lim for lim in run["output"]["limitations"])
    with conn.transaction(), conn.cursor() as cur:
        cur.execute("SELECT status FROM test_runs WHERE investigation_id = %s", (result["ids"]["investigation"],))
        assert [r["status"] for r in cur.fetchall()] == ["Unreachable", "Unreachable"]
    # The investigation still completes; the gap is reported, not hidden.
    assert one(conn, "SELECT status FROM investigations WHERE id = %s", result["ids"]["investigation"])["status"] == "Completed"


def test_a_retry_does_not_run_the_tests_again(
    conn: psycopg.Connection[Any], settings: Settings, repos_root: Path, monkeypatch: Any,
) -> None:
    requests: list[dict[str, Any]] = []
    configured = with_sandbox(settings, monkeypatch, fake_sandbox(requests, fail_marker='item["warehouse"]'))
    result = investigate_fixture(conn, configured, repos_root, "inventory-service", datetime(2026, 2, 6, 14, 30, tzinfo=UTC),
                                 "2026-02-06T14:00:00", "2026-02-06T15:00:00")
    ids = result["ids"]
    with conn.transaction():
        conn.execute("UPDATE investigation_jobs SET status = 'Queued', locked_by = NULL WHERE id = %s", (ids["job"],))
        conn.execute("UPDATE investigations SET status = 'Running' WHERE id = %s", (ids["investigation"],))
    local = Settings.model_validate({**configured.model_dump(), "database_url": settings.database_url.get_secret_value(),
                                     "repos_root": repos_root})
    job = claim_next(conn, local.worker_id, local.lease_seconds)
    assert job is not None
    assert process_job(conn, job, ReplayProvider(local.recordings_dir), local) == "succeeded"
    assert len(requests) == 2
    assert one(conn, "SELECT count(*) AS n FROM test_runs WHERE investigation_id = %s", ids["investigation"])["n"] == 2


def test_the_suspect_and_parent_runs_never_overlap(
    conn: psycopg.Connection[Any], settings: Settings, repos_root: Path, monkeypatch: Any,
) -> None:
    requests: list[dict[str, Any]] = []
    configured = with_sandbox(settings, monkeypatch, fake_sandbox(requests, fail_marker='item["warehouse"]', delay=0.3))
    investigate_fixture(conn, configured, repos_root, "inventory-service", datetime(2026, 2, 6, 14, 30, tzinfo=UTC),
                        "2026-02-06T14:00:00", "2026-02-06T15:00:00")
    first, second = requests
    assert second["started"] >= first["finished"], "two copies of one repository's tests ran at the same time"
    assert [r["broken"] for r in requests] == [True, False]  # suspect commit first, then its parent
