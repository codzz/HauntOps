"""End-to-end worker processing against a real PostgreSQL schema. All model responses here are test data."""

from __future__ import annotations

import json
from pathlib import Path
from typing import Any

import httpx
import jsonschema
import psycopg
from pydantic import SecretStr

from hauntops_worker.config import Settings
from hauntops_worker.jobs import claim_next
from hauntops_worker.models import LiveProvider, RecordingProvider, ReplayProvider
from hauntops_worker.processor import process_job
from tests.conftest import CONTRACTS, events, one, seed_job

EVENT_SCHEMA = json.loads((CONTRACTS / "incident-event.schema.json").read_text(encoding="utf-8"))
TRIAGE_SCHEMA = json.loads((CONTRACTS / "triage-output.schema.json").read_text(encoding="utf-8"))

# Test data only: what a mocked model endpoint returns. Never used outside tests.
GOOD_RESPONSE = {
    "summary": "TEST DATA: checkout requests return HTTP 500 after a deploy.",
    "severityAssessment": "High",
    "affectedServices": ["orders", "inventory"],
    "missingInformation": ["Error logs from the failing requests."],
    "findings": ["Failures started after the latest deploy, as reported."],
}


def mock_live(content: str, calls: list[httpx.Request] | None = None) -> LiveProvider:
    def handler(request: httpx.Request) -> httpx.Response:
        if calls is not None:
            calls.append(request)
        return httpx.Response(200, json={"choices": [{"message": {"content": content}}]})

    return LiveProvider(provider="test-mock", model="test-model", endpoint="https://model.test/v1",
                        api_key=SecretStr("test-key-not-real"), timeout_seconds=5, transport=httpx.MockTransport(handler))


def event_message(row: dict[str, Any]) -> dict[str, Any]:
    """The contract shape the API builds from a stored event row."""
    return {
        "schemaVersion": 1, "id": str(row["id"]), "sequence": row["sequence"], "projectId": str(row["project_id"]),
        "incidentId": str(row["incident_id"]), "investigationId": str(row["investigation_id"]), "type": row["type"],
        "payload": row["payload"], "origin": row["origin"], "createdAt": row["created_at"].isoformat(),
    }


def assert_events_have_outbox_rows_and_match_contract(conn: psycopg.Connection[Any], evs: list[dict[str, Any]]) -> None:
    for e in evs:
        jsonschema.validate(event_message(e), EVENT_SCHEMA)
        n = one(conn, "SELECT count(*) AS n FROM outbox_messages WHERE payload->>'eventId' = %s", str(e["id"]))["n"]
        assert n == 1, f"event {e['type']} has {n} outbox rows"


def run_one(conn: psycopg.Connection[Any], settings: Settings, provider: Any) -> str:
    job = claim_next(conn, settings.worker_id, settings.lease_seconds)
    assert job is not None
    return process_job(conn, job, provider, settings)


def test_replay_without_a_recording_reports_unavailable_and_completes_honestly(conn: psycopg.Connection[Any], settings: Settings) -> None:
    ids = seed_job(conn)
    assert run_one(conn, settings, ReplayProvider(settings.recordings_dir)) == "succeeded"

    assert one(conn, "SELECT status FROM investigation_jobs WHERE id = %s", ids["job"])["status"] == "Succeeded"
    assert one(conn, "SELECT status FROM investigations WHERE id = %s", ids["investigation"])["status"] == "Completed"
    # The investigation is over, so the incident goes back to Open for a person to resolve.
    assert one(conn, "SELECT status FROM incidents WHERE id = %s", ids["incident"])["status"] == "Open"
    run = one(conn, "SELECT status, output FROM agent_runs WHERE investigation_id = %s AND agent_name = %s", ids["investigation"], "triage")
    assert run["status"] == "Unavailable"
    output = run["output"]
    jsonschema.validate(output, TRIAGE_SCHEMA)
    assert output["status"] == "unavailable"
    assert output["severityAssessment"] is None and output["affectedServices"] == [] and output["modelCall"] is None
    assert any("No recorded model run" in limitation for limitation in output["limitations"])
    # Deterministic facts are still reported.
    assert output["timeWindow"]["basis"].startswith("Reported start time")
    assert "No affected service was specified on the incident." in output["missingInformation"]

    evs = events(conn, ids["investigation"])
    assert [e["type"] for e in evs] == ["investigation.started", "agent.started", "agent.unavailable",
                                        "agent.started", "agent.unavailable",  # metrics: no Prometheus connected
                                        "agent.started", "agent.unavailable",  # deployments: no CI/CD connected
                                        "agent.started", "agent.unavailable", "agent.started", "agent.unavailable",
                                        "agent.started", "agent.unavailable", "agent.started", "agent.unavailable",
                                        "agent.started", "report.generated", "agent.completed", "investigation.completed"]
    # No logs were ingested for this project, and the log investigator says so.
    logs = one(conn, "SELECT status, output FROM agent_runs WHERE investigation_id = %s AND agent_name = %s", ids["investigation"], "log_investigator")
    assert logs["status"] == "Unavailable" and "No log records exist for this project" in logs["output"]["limitations"][0]
    assert all(e["origin"] == "Live" for e in evs)  # nothing was replayed, so nothing is labelled recorded
    # No repository is connected, and the code investigator says so.
    code = one(conn, "SELECT status, output FROM agent_runs WHERE investigation_id = %s AND agent_name = %s", ids["investigation"], "code_investigator")
    assert code["status"] == "Unavailable" and code["output"]["limitations"] == ["No repository is connected to this project."]
    tests = one(conn, "SELECT status, output FROM agent_runs WHERE investigation_id = %s AND agent_name = %s", ids["investigation"], "test_runner")
    assert tests["status"] == "Unavailable" and "no suspect commit" in tests["output"]["summary"]
    analyst = one(conn, "SELECT status, output FROM agent_runs WHERE investigation_id = %s AND agent_name = %s", ids["investigation"], "analyst_critic")
    assert analyst["status"] == "Unavailable" and analyst["output"]["hypotheses"] == []
    report = one(conn, "SELECT content, markdown FROM incident_reports WHERE investigation_id = %s", ids["investigation"])
    assert report["content"]["leadingHypothesis"] is None and "No hypothesis could be formed" in report["markdown"]
    assert evs[-1]["payload"]["stagesRun"] == ["triage", "log_investigator", "metrics_investigator", "deployment_investigator", "code_investigator", "test_runner", "analyst_critic", "report"]
    assert evs[-1]["payload"]["stagesNotYetAvailable"] == []
    assert_events_have_outbox_rows_and_match_contract(conn, evs)


def test_live_run_is_recorded_and_the_recording_replays_as_a_recorded_run(conn: psycopg.Connection[Any], settings: Settings) -> None:
    calls: list[httpx.Request] = []
    first = seed_job(conn)
    recorder = RecordingProvider(mock_live(json.dumps(GOOD_RESPONSE), calls), settings.recordings_dir)
    assert run_one(conn, settings, recorder) == "succeeded"
    assert len(calls) == 1
    assert calls[0].headers["Authorization"] == "Bearer test-key-not-real"
    recordings = list(Path(settings.recordings_dir).glob("triage-*.json"))
    assert len(recordings) == 1
    live_output = one(conn, "SELECT output FROM agent_runs WHERE investigation_id = %s AND agent_name = %s", first["investigation"], "triage")["output"]
    assert live_output["modelCall"]["origin"] == "Live"

    # A second incident with identical input replays the recording without any model call.
    second = seed_job(conn)
    replay = ReplayProvider(settings.recordings_dir)
    assert replay.recording_count == 1
    assert run_one(conn, settings, replay) == "succeeded"
    assert len(calls) == 1

    run = one(conn, "SELECT status, output FROM agent_runs WHERE investigation_id = %s AND agent_name = %s", second["investigation"], "triage")
    assert run["status"] == "Completed"
    output = run["output"]
    jsonschema.validate(output, TRIAGE_SCHEMA)
    assert output["modelCall"]["origin"] == "Recorded" and output["modelCall"]["recordingId"]
    assert output["severityAssessment"] == "High"
    # "inventory" is not a registered service, so it is dropped and the limitation says so.
    assert output["affectedServices"] == ["orders"]
    assert any("not registered in the project: inventory" in item for item in output["limitations"])
    assert any("replayed from a recorded run" in item for item in output["limitations"])

    evs = events(conn, second["investigation"])
    completed = next(e for e in evs if e["type"] == "agent.completed")
    assert completed["origin"] == "Recorded" and completed["payload"]["modelOrigin"] == "Recorded"
    assert_events_have_outbox_rows_and_match_contract(conn, evs)


def test_model_output_that_breaks_the_schema_is_rejected_not_used(conn: psycopg.Connection[Any], settings: Settings) -> None:
    ids = seed_job(conn)
    bad = dict(GOOD_RESPONSE, severityAssessment="Catastrophic", rootCause="TEST DATA: invented commit abc123")
    calls: list[httpx.Request] = []
    assert run_one(conn, settings, mock_live(json.dumps(bad), calls)) == "succeeded"
    assert len(calls) == settings.max_validation_retries + 1  # bounded retries for live output

    run = one(conn, "SELECT status, output, error FROM agent_runs WHERE investigation_id = %s AND agent_name = %s", ids["investigation"], "triage")
    assert run["status"] == "Failed"
    output = run["output"]
    jsonschema.validate(output, TRIAGE_SCHEMA)
    assert output["severityAssessment"] is None and output["affectedServices"] == []
    assert "abc123" not in json.dumps(output)  # nothing from the rejected output is kept
    assert len(output["errors"]) == settings.max_validation_retries + 1
    assert [e["type"] for e in events(conn, ids["investigation"])][2] == "agent.failed"


def test_non_json_model_output_is_rejected(conn: psycopg.Connection[Any], settings: Settings) -> None:
    ids = seed_job(conn)
    assert run_one(conn, settings, mock_live("Sure! Here is the triage: it's the database.")) == "succeeded"
    output = one(conn, "SELECT output FROM agent_runs WHERE investigation_id = %s AND agent_name = %s", ids["investigation"], "triage")["output"]
    assert output["status"] == "failed"
    assert "not valid JSON" in output["errors"][0]


def test_a_retried_job_reuses_finished_stages(conn: psycopg.Connection[Any], settings: Settings) -> None:
    ids = seed_job(conn)
    calls: list[httpx.Request] = []
    provider = mock_live(json.dumps(GOOD_RESPONSE), calls)
    assert run_one(conn, settings, provider) == "succeeded"
    # Simulate a retry of the same job (for example after a crash right before the final commit).
    with conn.transaction():
        conn.execute("UPDATE investigation_jobs SET status = 'Queued', locked_by = NULL WHERE id = %s", (ids["job"],))
        conn.execute("UPDATE investigations SET status = 'Running' WHERE id = %s", (ids["investigation"],))
    assert run_one(conn, settings, provider) == "succeeded"
    assert len(calls) == 1  # the model was not called again
    assert one(conn, "SELECT count(*) AS n FROM agent_runs WHERE investigation_id = %s", ids["investigation"])["n"] == 8  # one per stage


def test_an_invalid_job_payload_is_dead_lettered_without_retry(conn: psycopg.Connection[Any], settings: Settings) -> None:
    ids = seed_job(conn, payload_override={"schemaVersion": 1, "unexpected": True})
    assert run_one(conn, settings, ReplayProvider(settings.recordings_dir)) == "dead_lettered"
    job = one(conn, "SELECT status, last_error FROM investigation_jobs WHERE id = %s", ids["job"])
    assert job["status"] == "DeadLettered" and "contract validation" in job["last_error"]
    assert one(conn, "SELECT status FROM investigations WHERE id = %s", ids["investigation"])["status"] == "Failed"
    assert one(conn, "SELECT count(*) AS n FROM agent_runs WHERE investigation_id = %s", ids["investigation"])["n"] == 0


def test_the_graph_iteration_limit_is_enforced(conn: psycopg.Connection[Any], settings: Settings) -> None:
    ids = seed_job(conn)
    # One step is fewer than the graph needs (START -> triage -> END), so LangGraph must stop it.
    limited = Settings.model_validate({**settings.model_dump(), "database_url": settings.database_url.get_secret_value(), "max_graph_iterations": 1})
    assert run_one(conn, limited, ReplayProvider(settings.recordings_dir)) == "dead_lettered"
    assert "iteration limit" in one(conn, "SELECT last_error FROM investigation_jobs WHERE id = %s", ids["job"])["last_error"]


def test_a_worker_that_lost_its_lease_writes_nothing_more(conn: psycopg.Connection[Any], settings: Settings) -> None:
    ids = seed_job(conn)
    job = claim_next(conn, settings.worker_id, settings.lease_seconds)
    assert job is not None
    with conn.transaction():  # another worker took over
        conn.execute("UPDATE investigation_jobs SET locked_by = 'other-worker' WHERE id = %s", (ids["job"],))
    assert process_job(conn, job, ReplayProvider(settings.recordings_dir), settings) == "lease_lost"
    assert events(conn, ids["investigation"]) == []
    assert one(conn, "SELECT status FROM investigation_jobs WHERE id = %s", ids["job"])["status"] == "Running"


def test_the_graph_runs_the_metrics_investigator_between_logs_and_code(conn: psycopg.Connection[Any], settings: Settings) -> None:
    ids = seed_job(conn)
    assert run_one(conn, settings, ReplayProvider(settings.recordings_dir)) == "succeeded"
    with conn.transaction(), conn.cursor() as cur:
        cur.execute("SELECT agent_name, status, output FROM agent_runs WHERE investigation_id = %s ORDER BY started_at", (ids["investigation"],))
        runs = cur.fetchall()
    names = [r["agent_name"] for r in runs]
    assert names.index("log_investigator") + 1 == names.index("metrics_investigator") < names.index("code_investigator")
    metrics = next(r for r in runs if r["agent_name"] == "metrics_investigator")
    assert metrics["status"] == "Unavailable"
    assert metrics["output"]["limitations"][0].startswith("No Prometheus is connected to this project")


def test_the_graph_runs_the_deployment_investigator_after_metrics(conn: psycopg.Connection[Any], settings: Settings) -> None:
    ids = seed_job(conn)
    assert run_one(conn, settings, ReplayProvider(settings.recordings_dir)) == "succeeded"
    with conn.transaction(), conn.cursor() as cur:
        cur.execute("SELECT agent_name, status, output FROM agent_runs WHERE investigation_id = %s ORDER BY started_at", (ids["investigation"],))
        runs = cur.fetchall()
    names = [r["agent_name"] for r in runs]
    assert names.index("metrics_investigator") + 1 == names.index("deployment_investigator") == names.index("code_investigator") - 1
    deployments = next(r for r in runs if r["agent_name"] == "deployment_investigator")
    assert deployments["status"] == "Unavailable"
    assert deployments["output"]["limitations"][0].startswith("No CI/CD source is connected")


def test_the_analyst_receives_the_incident_start_and_the_ci_cd_status(conn: psycopg.Connection[Any], settings: Settings,
                                                                       monkeypatch: Any) -> None:
    from hauntops_worker import processor

    seen: dict[str, Any] = {}
    real = processor.analyse

    def spy(*args: Any, **kwargs: Any) -> Any:
        seen.update(kwargs)
        return real(*args, **kwargs)

    monkeypatch.setattr(processor, "analyse", spy)
    seed_job(conn)
    assert run_one(conn, settings, ReplayProvider(settings.recordings_dir)) == "succeeded"
    assert seen["incident_at"].isoformat() == "2026-01-15T10:00:00+00:00"
    assert seen["deployments_output"]["agent"] == "deployment_investigator"
