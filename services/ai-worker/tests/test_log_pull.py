"""
Investigations read logs from connected sources (here a fake Grafana Loki) before the log investigator runs, so a project
needs no pushed logs. Test data only; no network.
"""

from __future__ import annotations

import json
import uuid
from datetime import UTC, datetime, timedelta
from typing import Any

import httpx
import psycopg
import pytest

from hauntops_worker import processor
from hauntops_worker.config import Settings
from hauntops_worker.jobs import claim_next
from hauntops_worker.logsources import open_log_pullers
from hauntops_worker.logsources.elastic import ElasticSource
from hauntops_worker.logsources.loki import LokiSource
from hauntops_worker.models import ReplayProvider
from hauntops_worker.processor import process_job
from hauntops_worker.secrets import protect

from .conftest import insert_logs, one, seed_job

OCCURRED = datetime(2026, 1, 15, 10, 0, tzinfo=UTC)
SERVER = "https://8.8.8.8:3100"
KEY = bytes(range(32))


def _ns(dt: datetime) -> str:
    return str(int(dt.timestamp() * 1_000_000_000))


def _fake_loki(calls: list[httpx.Request] | None = None, status: int = 200) -> httpx.MockTransport:
    def handler(request: httpx.Request) -> httpx.Response:
        if calls is not None:
            calls.append(request)
        if status != 200:
            return httpx.Response(status)
        values = [[_ns(OCCURRED + timedelta(minutes=5, seconds=i)), f"Payment gateway timeout after {5000 + i}ms (test data)"] for i in range(4)]
        return httpx.Response(200, json={"status": "success", "data": {"resultType": "streams", "result": [
            {"stream": {"service_name": "payments", "level": "error"}, "values": values}]}})
    return httpx.MockTransport(handler)


def _use_pullers(monkeypatch: pytest.MonkeyPatch, *pullers: Any, notes: list[str] | None = None) -> None:
    monkeypatch.setattr(processor, "open_log_pullers", lambda *_args, **_kw: (list(pullers), list(notes or [])))


def _run(conn: psycopg.Connection[Any], settings: Settings) -> None:
    job = claim_next(conn, settings.worker_id, settings.lease_seconds)
    assert job is not None
    assert process_job(conn, job, ReplayProvider(settings.recordings_dir), settings) == "succeeded"


def _log_output(conn: psycopg.Connection[Any], investigation_id: uuid.UUID) -> dict[str, Any]:
    run = one(conn, "SELECT output FROM agent_runs WHERE investigation_id = %s AND agent_name = 'log_investigator'", investigation_id)
    return dict(run["output"])


def test_pulled_records_become_evidence_like_pushed_ones(conn: psycopg.Connection[Any], settings: Settings,
                                                         monkeypatch: pytest.MonkeyPatch) -> None:
    ids = seed_job(conn)
    calls: list[httpx.Request] = []
    _use_pullers(monkeypatch, LokiSource({"baseUrl": SERVER, "auth": "none", "query": '{service_name=~"{services}"}'}, None,
                                         transport=_fake_loki(calls)))
    _run(conn, settings)

    output = _log_output(conn, ids["investigation"])
    assert output["status"] == "completed"
    assert output["recordsScanned"] == 4
    (group,) = output["errorGroups"]
    assert group["service"] == "payments" and group["count"] == 4
    evidence = one(conn, "SELECT reliability_notes, metadata FROM evidence WHERE id = %s", uuid.UUID(group["evidenceId"]))
    assert evidence["metadata"]["sources"] == ["loki"]
    assert evidence["reliability_notes"].startswith("Read from loki at investigation time")
    stored = one(conn, "SELECT count(*) AS n, bool_and(pulled) AS pulled, min(origin) AS origin FROM log_records WHERE project_id = %s", ids["project"])
    assert (stored["n"], stored["pulled"], stored["origin"]) == (4, True, "Live")
    # The window is the triage window and every project service is asked for, since none was reported.
    params = calls[0].url.params
    assert params["start"] == _ns(OCCURRED - timedelta(hours=2)) and params["end"] == _ns(OCCURRED + timedelta(hours=1))
    assert params["query"] == '{service_name=~"orders|payments"}'


def test_pulling_the_same_window_twice_stores_each_record_once(conn: psycopg.Connection[Any], settings: Settings) -> None:
    ids = seed_job(conn)
    job = claim_next(conn, settings.worker_id, settings.lease_seconds)
    assert job is not None
    ctx = processor.load_context(conn, job, settings)
    source = LokiSource({"baseUrl": SERVER, "auth": "none", "query": "{job=\"x\"}"}, None, transport=_fake_loki())
    start, end = OCCURRED - timedelta(hours=2), OCCURRED + timedelta(hours=1)
    first = processor.pull_logs(conn, ctx, start, end, lambda: ([source], []))
    second = processor.pull_logs(conn, ctx, start, end, lambda: ([source], []))
    assert first.sources_read == ["loki"] and second.sources_read == ["loki"]
    assert one(conn, "SELECT count(*) AS n FROM log_records WHERE project_id = %s", ids["project"])["n"] == 4


def test_an_unreachable_source_is_a_limitation_and_pushed_logs_still_count(conn: psycopg.Connection[Any], settings: Settings,
                                                                           monkeypatch: pytest.MonkeyPatch) -> None:
    ids = seed_job(conn)
    insert_logs(conn, ids["project"], [{"at": OCCURRED + timedelta(minutes=1), "service": "orders", "message": "checkout failed (test data)"}],
                origin="Live")
    _use_pullers(monkeypatch, LokiSource({"baseUrl": SERVER, "auth": "bearer", "query": "{job=\"x\"}"}, None, transport=_fake_loki(status=401)),
                 notes=["Elastic was not read: its saved settings are incomplete. Save them again on the Integrations page."])
    _run(conn, settings)

    output = _log_output(conn, ids["investigation"])
    assert output["status"] == "completed" and output["recordsScanned"] == 1
    assert any(item.startswith("Loki was not read: Loki refused the credential") for item in output["limitations"])
    assert any(item.startswith("Elastic was not read") for item in output["limitations"])


def test_a_source_that_answers_with_nothing_says_so(conn: psycopg.Connection[Any], settings: Settings,
                                                    monkeypatch: pytest.MonkeyPatch) -> None:
    ids = seed_job(conn)

    def empty(_: httpx.Request) -> httpx.Response:
        return httpx.Response(200, json={"hits": {"hits": []}})

    _use_pullers(monkeypatch, ElasticSource({"baseUrl": SERVER, "auth": "none", "index": "logs-*", "fields": {}}, None,
                                            transport=httpx.MockTransport(empty)))
    _run(conn, settings)
    output = _log_output(conn, ids["investigation"])
    assert output["status"] == "completed"
    assert any("elastic returned no records" in item for item in output["limitations"])


def test_failed_sources_and_no_pushed_logs_leave_the_stage_unavailable_with_the_reason(conn: psycopg.Connection[Any], settings: Settings,
                                                                                         monkeypatch: pytest.MonkeyPatch) -> None:
    ids = seed_job(conn)
    _use_pullers(monkeypatch, LokiSource({"baseUrl": SERVER, "auth": "none", "query": "{job=\"x\"}"}, None, transport=_fake_loki(status=503)))
    _run(conn, settings)
    output = _log_output(conn, ids["investigation"])
    assert output["status"] == "unavailable"
    assert output["limitations"][0].startswith("No log records exist for this project")
    assert any("Loki answered HTTP 503" in item for item in output["limitations"])


def test_open_log_pullers_reads_settings_and_decrypts_only_this_projects_credentials(conn: psycopg.Connection[Any]) -> None:
    ids = seed_job(conn)
    other = seed_job(conn)
    loki_id, elastic_id = uuid.uuid4(), uuid.uuid4()
    with conn.transaction(), conn.cursor() as cur:
        cur.execute("""INSERT INTO integrations (id, project_id, kind, config, secret_ciphertext, secret_hint, status, created_by, created_at, updated_at)
                       VALUES (%s, %s, 'Loki', %s::jsonb, NULL, NULL, 'NotTested', %s, now(), now())""",
                    (loki_id, ids["project"], json.dumps({"baseUrl": SERVER, "auth": "none", "query": "{job=\"x\"}"}), None))
        cur.execute("""INSERT INTO integrations (id, project_id, kind, config, secret_ciphertext, secret_hint, status, created_by, created_at, updated_at)
                       VALUES (%s, %s, 'Elastic', %s::jsonb, %s, 'real', 'NotTested', %s, now(), now())""",
                    (elastic_id, other["project"], json.dumps({"baseUrl": SERVER, "auth": "apiKey", "index": "logs-*", "fields": {}}),
                     protect(KEY, "elastic-key-test", f"integration:{elastic_id}:Elastic"), None))

    pullers, notes = open_log_pullers(conn, ids["project"], KEY, allow_private=False)
    assert [p.name for p in pullers] == ["loki"] and notes == []
    pullers, notes = open_log_pullers(conn, other["project"], None, allow_private=False)
    assert pullers == [] and "HAUNTOPS_ENCRYPTION_KEY" in notes[0]
    pullers, notes = open_log_pullers(conn, other["project"], KEY, allow_private=False)
    assert [p.name for p in pullers] == ["elastic"]


class _Exploding:
    name = "loki"

    def pull(self, *_: Any) -> Any:
        raise KeyError("unexpected shape")


def test_an_unexpected_error_in_a_source_is_a_limitation_not_a_failed_job(conn: psycopg.Connection[Any], settings: Settings,
                                                                           monkeypatch: pytest.MonkeyPatch) -> None:
    ids = seed_job(conn)
    _use_pullers(monkeypatch, _Exploding())
    _run(conn, settings)
    output = _log_output(conn, ids["investigation"])
    assert any(item.startswith("Loki was not read: its answer could not be used (KeyError)") for item in output["limitations"])
    assert one(conn, "SELECT status FROM investigations WHERE id = %s", ids["investigation"])["status"] == "Completed"


def test_nul_characters_and_lone_surrogates_in_pulled_text_are_stored_cleaned(conn: psycopg.Connection[Any], settings: Settings) -> None:
    from hauntops_worker.logsources.base import PulledRecord, PullResult

    class Garbled:
        name = "loki"

        def pull(self, *_: Any) -> PullResult:
            return PullResult("loki", [PulledRecord(OCCURRED, "Error", "pay" + chr(0) + "ments", "bad" + chr(0) + " line " + chr(0xD800),
                                                    "req" + chr(0), "x" * 300)], False)

    ids = seed_job(conn)
    job = claim_next(conn, settings.worker_id, settings.lease_seconds)
    assert job is not None
    ctx = processor.load_context(conn, job, settings)
    outcome = processor.pull_logs(conn, ctx, OCCURRED - timedelta(hours=1), OCCURRED + timedelta(hours=1), lambda: ([Garbled()], []))
    assert outcome.sources_read == ["loki"]
    row = one(conn, "SELECT service, message, request_id, source_record_id FROM log_records WHERE project_id = %s", ids["project"])
    assert (row["service"], row["message"], row["request_id"]) == ("payments", "bad line " + chr(0xFFFD), "req")
    assert row["source_record_id"].startswith("sha256:")  # too long to store as is, so hashed rather than cut


def test_the_analyst_baseline_counts_pushed_records_only(conn: psycopg.Connection[Any], settings: Settings) -> None:
    ids = seed_job(conn)
    job = claim_next(conn, settings.worker_id, settings.lease_seconds)
    assert job is not None
    ctx = processor.load_context(conn, job, settings)
    insert_logs(conn, ids["project"], [{"at": OCCURRED - timedelta(minutes=30), "service": "payments", "message": "fine (test data)", "level": "Info"}],
                origin="Live")
    with conn.transaction():
        conn.execute("UPDATE log_records SET pulled = true WHERE project_id = %s", (ids["project"],))
    prior = processor.errors_before(conn, ctx, "payments", "x", OCCURRED - timedelta(hours=24), OCCURRED)
    assert prior.records_in_window == 0
