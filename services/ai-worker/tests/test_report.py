"""Report stage over a full fixture investigation (DEMO DATA) with a fake sandbox."""

from __future__ import annotations

import json
import uuid
from datetime import UTC, datetime
from pathlib import Path
from typing import Any

import jsonschema
import psycopg

from hauntops_worker.config import Settings

from .conftest import CONTRACTS, FIXTURE_HEADS, events, one, seed_job
from .test_code_investigator import investigate_fixture
from .test_test_runner import fake_sandbox, with_sandbox

SCHEMA = json.loads((CONTRACTS / "incident-report.schema.json").read_text(encoding="utf-8"))
OUTPUT_SCHEMA = json.loads((CONTRACTS / "report-output.schema.json").read_text(encoding="utf-8"))


def resolved_incident(conn: psycopg.Connection[Any], project_id: Any, title: str, note: str) -> uuid.UUID:
    incident = uuid.uuid4()
    with conn.transaction():
        conn.execute(
            """INSERT INTO incidents (id, project_id, title, description, severity, status, source, origin, created_at, resolved_at, resolution_note)
               VALUES (%s, %s, %s, 'earlier incident (test data)', 'High', 'Resolved', 'manual', 'Demo', now(), now(), %s)""",
            (incident, project_id, title, note))
    return incident


def test_the_report_cites_stored_evidence_and_labels_demo_data(
    conn: psycopg.Connection[Any], settings: Settings, repos_root: Path, monkeypatch: Any,
) -> None:
    configured = with_sandbox(settings, monkeypatch, fake_sandbox([], fail_marker='item["warehouse"]'))
    # The job's project is created inside investigate_fixture, so similar incidents are added through a second project
    # first (must never appear) and checked afterwards for the job's own project.
    other = seed_job(conn)
    with conn.transaction():
        conn.execute("UPDATE investigation_jobs SET status = 'Succeeded' WHERE id = %s", (other["job"],))
    resolved_incident(conn, other["project"], "Checkout errors in another project", "Not this project's fix.")

    result = investigate_fixture(conn, configured, repos_root, "inventory-service", datetime(2026, 2, 6, 14, 30, tzinfo=UTC),
                                 "2026-02-06T14:00:00", "2026-02-06T15:00:00")
    ids = result["ids"]
    run = one(conn, "SELECT status, output FROM agent_runs WHERE investigation_id = %s AND agent_name = 'report'", ids["investigation"])
    jsonschema.validate(run["output"], OUTPUT_SCHEMA)
    report = one(conn, "SELECT * FROM incident_reports WHERE investigation_id = %s", ids["investigation"])
    assert str(report["id"]) == run["output"]["reportId"]
    content = report["content"]
    jsonschema.validate(content, SCHEMA)

    assert content["origin"] == "Demo" and report["origin"] == "Demo"
    assert content["leadingHypothesis"]["kind"] == "code_change" and content["leadingHypothesis"]["status"] == "Supported"
    refs = {e["ref"]: e for e in content["evidence"]}
    stored = {str(r["id"]) for r in conn.execute("SELECT id FROM evidence WHERE investigation_id = %s", (ids["investigation"],)).fetchall()}
    assert {e["id"] for e in content["evidence"]} == stored  # every evidence row, and nothing else
    assert content["knownFacts"] and all(ref in refs for f in content["knownFacts"] for ref in f["evidenceRefs"])
    assert all(ref in refs for h in content["hypotheses"] for ref in h["supportingRefs"] + h["contradictingRefs"])
    assert [r["role"] for r in content["testRuns"]] == ["suspect", "parent"]
    assert any(FIXTURE_HEADS["inventory-service"][:10] in t["label"] for t in content["timeline"])
    assert content["similarIncidents"] == []  # the other project's incident is never suggested

    md = report["markdown"]
    assert "DEMO DATA" in md and "It is not a probability." in md and "No model wrote this report." in md
    assert "## What remains unknown" in md and "| E1 |" in md
    assert [e["type"] for e in events(conn, ids["investigation"])][-3:] == ["report.generated", "agent.completed", "investigation.completed"]


def test_similar_resolved_incidents_of_the_same_project_are_hints(
    conn: psycopg.Connection[Any], settings: Settings, repos_root: Path, monkeypatch: Any,
) -> None:
    configured = with_sandbox(settings, monkeypatch, fake_sandbox([], fail_marker='item["warehouse"]'))
    def seed_with_history(conn_: psycopg.Connection[Any], **kwargs: Any) -> dict[str, Any]:
        ids = seed_job(conn_, **kwargs)
        resolved_incident(conn_, ids["project"], "Checkout errors after deploy", "Rolled back the release (test data).")
        return ids

    monkeypatch.setattr("tests.test_code_investigator.seed_job", seed_with_history)
    result = investigate_fixture(conn, configured, repos_root, "inventory-service", datetime(2026, 2, 6, 14, 30, tzinfo=UTC),
                                 "2026-02-06T14:00:00", "2026-02-06T15:00:00")
    content = one(conn, "SELECT content FROM incident_reports WHERE investigation_id = %s", result["ids"]["investigation"])["content"]
    assert [s["title"] for s in content["similarIncidents"]] == ["Checkout errors after deploy"]
    assert "hints, not evidence" in one(conn, "SELECT markdown FROM incident_reports WHERE investigation_id = %s",
                                        result["ids"]["investigation"])["markdown"]
