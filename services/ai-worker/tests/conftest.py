"""
Test database: a throwaway PostgreSQL container with the schema from database/schema.sql, which is
generated from the API's EF Core migrations (scripts/export-schema.ps1). Requires Docker.
"""

from __future__ import annotations

import json
import subprocess
import sys
import uuid
from collections.abc import Iterator
from datetime import UTC, datetime
from pathlib import Path
from typing import Any

import psycopg
import pytest
from psycopg.rows import dict_row
from testcontainers.community.postgres import PostgresContainer

from hauntops_worker.config import Settings

REPO = Path(__file__).resolve().parents[3]
SCHEMA = REPO / "database" / "schema.sql"
CONTRACTS = REPO / "contracts"

# Head commits of the demo fixture repositories (DEMO DATA). Fixed author, dates and LF endings make them
# identical on every machine.
FIXTURE_HEADS = {
    "inventory-service": "e9663d933bbc4d46f727de279a2276c2bd1f428d",
    "sample-ecommerce": "e1bc4c6a2ab8d42214b17f00f42cf2653380180a",
}


@pytest.fixture(scope="session")
def repos_root(tmp_path_factory: pytest.TempPathFactory) -> Path:
    """Builds the demo fixture repositories once per test session."""
    root = tmp_path_factory.mktemp("repos")
    out = subprocess.run([sys.executable, str(REPO / "demo" / "build_fixture_repos.py"), str(root)],
                         capture_output=True, text=True, check=True).stdout
    built = dict(line.split() for line in out.splitlines())
    assert built == FIXTURE_HEADS, "fixture repositories are not deterministic"
    return root


@pytest.fixture(scope="session")
def database_url() -> Iterator[str]:
    with PostgresContainer("postgres:17-alpine", driver=None) as pg:
        url = pg.get_connection_url()
        with psycopg.connect(url, autocommit=True) as conn:
            conn.execute(SCHEMA.read_text(encoding="utf-8"))
        yield url


@pytest.fixture
def conn(database_url: str) -> Iterator[psycopg.Connection[dict[str, Any]]]:
    with psycopg.connect(database_url, row_factory=dict_row, autocommit=True) as c:
        c.execute(
            "TRUNCATE outbox_messages, incident_events, evidence, log_records, agent_runs, investigation_jobs, investigations, "
            "incidents, project_services, project_members, projects, users CASCADE"
        )
    with psycopg.connect(database_url, row_factory=dict_row, autocommit=False) as c:
        yield c


@pytest.fixture
def settings(database_url: str, tmp_path: Path) -> Settings:
    return Settings(
        database_url=database_url, recordings_dir=tmp_path / "recordings", worker_id="test-worker",
        lease_seconds=30, retry_backoff_base_seconds=10, retry_backoff_max_seconds=300,
    )


def seed_job(
    conn: psycopg.Connection[Any],
    *,
    description: str = "Checkout requests fail with HTTP 500 since the latest deploy. Customers cannot place orders.",
    occurred_at: datetime | None = datetime(2026, 1, 15, 10, 0, tzinfo=UTC),
    services: tuple[str, ...] = ("orders", "payments"),
    max_attempts: int = 3,
    payload_override: dict[str, Any] | None = None,
) -> dict[str, uuid.UUID]:
    """Insert a project, incident, queued investigation and job, the way the API does. Test data only."""
    ids = {k: uuid.uuid4() for k in ("project", "incident", "investigation", "job", "user")}
    with conn.transaction(), conn.cursor() as cur:
        cur.execute("INSERT INTO projects (id, name, default_branch, origin, created_at) VALUES (%s, 'test project', 'main', 'Demo', now())",
                    (ids["project"],))
        for name in services:
            cur.execute("INSERT INTO project_services (id, project_id, name) VALUES (%s, %s, %s)", (uuid.uuid4(), ids["project"], name))
        cur.execute(
            """INSERT INTO incidents (id, project_id, title, description, severity, status, source, origin, occurred_at, created_at)
               VALUES (%s, %s, 'Checkout errors (test data)', %s, 'High', 'Investigating', 'manual', 'Demo', %s, now())""",
            (ids["incident"], ids["project"], description, occurred_at),
        )
        cur.execute(
            """INSERT INTO investigations (id, project_id, incident_id, status, model_origin, created_at)
               VALUES (%s, %s, %s, 'Queued', 'Recorded', now())""",
            (ids["investigation"], ids["project"], ids["incident"]),
        )
        payload = payload_override or {
            "schemaVersion": 1, "investigationId": str(ids["investigation"]), "incidentId": str(ids["incident"]),
            "projectId": str(ids["project"]), "requestedBy": str(ids["user"]), "requestedAt": datetime.now(UTC).isoformat(),
        }
        cur.execute(
            """INSERT INTO investigation_jobs (id, project_id, investigation_id, status, attempts, max_attempts, available_at,
                                                idempotency_key, payload, created_at, updated_at)
               VALUES (%s, %s, %s, 'Queued', 0, %s, now(), %s, %s::jsonb, now(), now())""",
            (ids["job"], ids["project"], ids["investigation"], max_attempts, f"investigation:{ids['investigation']}", json.dumps(payload)),
        )
    return ids


def events(conn: psycopg.Connection[Any], investigation_id: uuid.UUID) -> list[dict[str, Any]]:
    with conn.transaction(), conn.cursor() as cur:
        cur.execute("SELECT * FROM incident_events WHERE investigation_id = %s ORDER BY sequence", (investigation_id,))
        return list(cur.fetchall())


def one(conn: psycopg.Connection[Any], sql: str, *params: Any) -> dict[str, Any]:
    with conn.transaction(), conn.cursor() as cur:
        cur.execute(sql, params)
        row = cur.fetchone()
        assert row is not None, sql
        return row


def insert_logs(conn: psycopg.Connection[Any], project_id: uuid.UUID, records: list[dict[str, Any]], origin: str = "Demo") -> None:
    """Insert log records the way the API's ingestion endpoint stores them. Test data only."""
    with conn.transaction(), conn.cursor() as cur:
        for i, r in enumerate(records):
            cur.execute(
                """INSERT INTO log_records (id, project_id, source, source_record_id, logged_at, level, service, message,
                                            request_id, trace_id, attributes, origin, ingested_at)
                   VALUES (%s, %s, 'test.jsonl', %s, %s, %s, %s, %s, %s, NULL, '{}'::jsonb, %s, now())""",
                (uuid.uuid4(), project_id, f"t-{uuid.uuid4().hex[:8]}-{i}", r["at"], r.get("level", "Error"), r["service"],
                 r["message"], r.get("request_id"), origin),
            )