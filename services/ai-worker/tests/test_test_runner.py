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
import uuid
from datetime import UTC, datetime
from pathlib import Path
from typing import Any

import httpx
import jsonschema
import psycopg
import pytest

from hauntops_worker.agents import test_runner as stage
from hauntops_worker.agents.code_investigator import LogSource
from hauntops_worker.config import Settings
from hauntops_worker.jobs import claim_next
from hauntops_worker.languages.runners import RunPlan
from hauntops_worker.models import ReplayProvider
from hauntops_worker.processor import process_job
from hauntops_worker.sandbox_client import SandboxClient, SandboxResult
from hauntops_worker.sandbox_client import TestCounts as Counts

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


NO_JAVA = "This sandbox has no Java. Tests for Java projects need the full sandbox: see docs/sandbox.md."


def refusing_sandbox(reason: str) -> httpx.MockTransport:
    """A sandbox that answers every request with "rejected", as the light one does for a missing toolchain."""
    def handler(request: httpx.Request) -> httpx.Response:
        result = {"schemaVersion": 1, "runId": json.loads(request.content)["runId"], "status": "rejected", "exitCode": None,
                  "durationMs": 0, "tests": None, "failedTests": [], "outputTail": "", "limitations": [reason]}
        jsonschema.validate(result, RESULT_SCHEMA)
        return httpx.Response(200, json=result)

    return httpx.MockTransport(handler)


def test_refused_runs_are_no_evidence_and_the_report_says_why_no_tests_ran(
    conn: psycopg.Connection[Any], settings: Settings, repos_root: Path, monkeypatch: Any,
) -> None:
    configured = with_sandbox(settings, monkeypatch, refusing_sandbox(NO_JAVA))
    result = investigate_fixture(conn, configured, repos_root, "inventory-service", datetime(2026, 2, 6, 14, 30, tzinfo=UTC),
                                 "2026-02-06T14:00:00", "2026-02-06T15:00:00")
    investigation = result["ids"]["investigation"]
    run = one(conn, "SELECT status, output FROM agent_runs WHERE investigation_id = %s AND agent_name = 'test_runner'", investigation)
    output = run["output"]
    jsonschema.validate(output, SCHEMA)
    assert run["status"] == "Unavailable" and output["evidenceIds"] == [] and output["errors"] == []
    assert output["summary"].startswith("No tests were run") and NO_JAVA in output["summary"]
    assert output["findings"] == ["No tests were run, so they say nothing for or against the suspect commit."]
    assert output["limitations"].count(NO_JAVA) == 1
    assert [r["status"] for r in output["runs"]] == ["rejected", "rejected"]
    assert one(conn, "SELECT count(*) AS n FROM evidence WHERE investigation_id = %s AND type = 'Reproduction'", investigation)["n"] == 0

    report = one(conn, "SELECT content, markdown FROM incident_reports WHERE investigation_id = %s", investigation)
    assert any(NO_JAVA in lim for lim in report["content"]["limitations"]) and NO_JAVA in report["markdown"]
    assert report["markdown"].count("pytest Rejected (the tests did not run)") == 2
    # Exactly the hypotheses and scores of an installation that has no sandbox at all.
    without = investigate_fixture(conn, settings, repos_root, "inventory-service", datetime(2026, 2, 6, 14, 30, tzinfo=UTC),
                                  "2026-02-06T14:00:00", "2026-02-06T15:00:00")
    scores = [one(conn, """SELECT json_agg(json_build_array(kind, status, investigative_score) ORDER BY rank) AS s
                           FROM hypotheses WHERE investigation_id = %s""", i)["s"] for i in (investigation, without["ids"]["investigation"])]
    assert scores[0] and scores[0] == scores[1]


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


SUSPECT, PARENT = "a" * 40, "b" * 40


class TwoCommitRepo:
    """The suspect commit and its parent; the archive names the commit, so the fake sandbox can tell the runs apart."""

    def commits(self, *_: Any) -> list[Any]:
        return [type("Commit", (), {"parents": (PARENT,)})()]

    def archive(self, sha: str, _: int) -> bytes:
        return sha.encode()


def compare(monkeypatch: Any, suspect: tuple[list[str], int, int], parent: tuple[list[str], int, int],
            parent_output: str = "", logs: list[LogSource] | None = None) -> tuple[dict[str, Any], Any]:
    """Run the stage on failing results given as (failed test names, failed count, total)."""
    plan = RunPlan(runner="pytest", target="", language="python", reason="test data")
    monkeypatch.setattr(stage, "discover", lambda *_: None)
    monkeypatch.setattr(stage, "plan_runs", lambda *_: ([plan], []))

    def sandbox(run_id: uuid.UUID, _runner: str, _target: str, archive: bytes) -> SandboxResult:
        names, failed, total = suspect if archive.decode() == SUSPECT else parent
        output = "suspect output" if archive.decode() == SUSPECT else parent_output
        return SandboxResult(run_id, "failed", 1, 10, Counts(total - failed, failed, 0, total), names, output, [])

    code = {"status": "completed", "suspects": [{"qualifiedName": "billing.invoice.build", "path": "billing/invoice.py",
                                                 "language": "python", "changedBy": [SUSPECT]}]}
    output, evidence = stage.investigate(TwoCommitRepo, code_output=code, run_sandbox=sandbox,  # type: ignore[arg-type]
                                         store_run=lambda *_: None, logs=logs or [], project_origin="Demo")
    data = output.model_dump(mode="json")
    jsonschema.validate(data, SCHEMA)
    return data, evidence[0]


def test_the_same_failing_tests_at_both_commits_are_not_said_to_fail_alike(monkeypatch: Any) -> None:
    data, evidence = compare(monkeypatch, (["t_old"], 1, 5), (["t_old"], 1, 5))
    assert "Their names do not show whether they fail for the same reason" in data["findings"][0]
    assert not any("predate" in f for f in data["findings"])
    assert evidence.metadata["outcome"] == "both_fail" and evidence.metadata["newlyFailing"] == []
    assert evidence.metadata["incidentAtParent"] == []


@pytest.mark.parametrize(("suspect", "parent"), [
    ((["t_new", "t_old"], 2, 5), (["t_old"], 1, 5)),  # perhaps skipped at the parent
    ((["t_new", "t_old"], 2, 6), (["t_old"], 1, 6)),  # perhaps new, with another test deleted
    ((["t_new"], 1, 5), (["t_old"], 1, 5)),           # perhaps the same test, renamed
])
def test_tests_that_fail_only_at_the_suspect_commit_are_named_without_a_conclusion(monkeypatch: Any, suspect: Any, parent: Any) -> None:
    data, evidence = compare(monkeypatch, suspect, parent)
    assert evidence.metadata["newlyFailing"] == ["t_new"]
    assert not any("predate" in f for f in data["findings"])
    assert "t_new" in data["findings"][1] and "flaky" in data["findings"][1]


def test_failures_without_names_are_not_said_to_predate_the_commit(monkeypatch: Any) -> None:
    data, _ = compare(monkeypatch, (["t_old"], 2, 5), (["t_old"], 1, 5))
    assert not any("predate" in f for f in data["findings"])


def test_the_incident_error_at_the_parent_is_stored(monkeypatch: Any) -> None:
    output = ("____ t_old ____\n    def build(item):\n>       return item['rate']\nE       KeyError: 'rate'\n\n"
              "billing/invoice.py:12: KeyError\n")
    message = "Traceback (most recent call last):\n  File \"/app/billing/invoice.py\", line 12, in build\nKeyError: 'rate'"
    result = (["tests/t.py::t_old"], 1, 5)
    _, evidence = compare(monkeypatch, result, result, output, [LogSource("log-1", "Demo", [message])])
    assert evidence.metadata["incidentAtParent"] == [
        {"logEvidenceId": "log-1", "symbol": "billing.invoice.build", "error": "KeyError: 'rate'"}]
