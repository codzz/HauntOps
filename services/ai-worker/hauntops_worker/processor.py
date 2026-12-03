"""
Runs one claimed job through the investigation graph and records everything it does.

Every stage is persisted as an agent_runs row plus events (with outbox rows) before anyone can see it.
Each write re-checks that this worker still holds the job lease. Stages that already finished in an
earlier attempt are reused, so retries are idempotent.
"""

from __future__ import annotations

import json
import time
import uuid
from collections.abc import Callable
from dataclasses import dataclass
from typing import Any, TypedDict

import psycopg
from langgraph.errors import GraphRecursionError
from langgraph.graph import END, START, StateGraph
from pydantic import ValidationError

from hauntops_worker.agents.triage import AGENT_NAME as TRIAGE, TriageInput, run_triage
from hauntops_worker.config import Settings
from hauntops_worker.contracts.generated.investigation_job_payload_schema import InvestigationJobPayload
from hauntops_worker.contracts.generated.triage_output_schema import TriageOutput
from hauntops_worker.db import Origin, append_event
from hauntops_worker.jobs import ClaimedJob, mark_succeeded, record_failure
from hauntops_worker.models import ModelProvider
from hauntops_worker.safety import redact, truncate

# Stages from the investigation plan that this worker version does not run yet. Reported, not hidden.
NOT_YET_AVAILABLE = ["log_investigator", "code_investigator", "analyst_critic", "report"]
_RUN_STATUS = {"completed": "Completed", "unavailable": "Unavailable", "failed": "Failed"}


class LeaseLost(Exception):
    """Another worker owns the job now. Stop without writing anything else."""


class NonRetryable(Exception):
    """Retrying cannot succeed (bad payload, missing incident, limits exceeded)."""


@dataclass(frozen=True)
class Context:
    job: ClaimedJob
    worker_id: str
    project_id: uuid.UUID
    incident_id: uuid.UUID
    investigation_id: uuid.UUID
    triage_input: TriageInput
    deadline: float


class GraphState(TypedDict):
    stages_run: list[str]


def load_context(conn: psycopg.Connection[Any], job: ClaimedJob, settings: Settings) -> Context:
    try:
        payload = InvestigationJobPayload.model_validate(job.payload)
    except ValidationError as ex:
        raise NonRetryable(f"Job payload failed contract validation ({ex.error_count()} error(s)).") from None
    if payload.investigationId != job.investigation_id or payload.projectId != job.project_id:
        raise NonRetryable("Job payload does not match the job's investigation or project.")

    with conn.transaction(), conn.cursor() as cur:
        # Scoped by project as well as id: a job can only ever read its own project's incident.
        cur.execute(
            """
            SELECT i.title, i.description, i.severity, i.occurred_at, i.created_at, s.name AS service_name
            FROM incidents i
            JOIN investigations v ON v.incident_id = i.id AND v.project_id = i.project_id
            LEFT JOIN project_services s ON s.id = i.service_id AND s.project_id = i.project_id
            WHERE i.id = %s AND i.project_id = %s AND v.id = %s
            """,
            (payload.incidentId, payload.projectId, payload.investigationId),
        )
        incident = cur.fetchone()
        if incident is None:
            raise NonRetryable("The incident or investigation for this job no longer exists in its project.")
        cur.execute("SELECT name FROM project_services WHERE project_id = %s ORDER BY name", (payload.projectId,))
        services = [r["name"] for r in cur.fetchall()]

    return Context(
        job=job, worker_id=settings.worker_id, project_id=payload.projectId, incident_id=payload.incidentId,
        investigation_id=payload.investigationId,
        triage_input=TriageInput(
            title=incident["title"], description=incident["description"], severity=incident["severity"],
            occurred_at=incident["occurred_at"], received_at=incident["created_at"],
            service_names=services, reported_service=incident["service_name"],
        ),
        deadline=time.monotonic() + settings.job_timeout_seconds,
    )


def _assert_lease(cur: psycopg.Cursor[Any], ctx: Context) -> None:
    cur.execute(
        "SELECT 1 FROM investigation_jobs WHERE id = %s AND locked_by = %s AND status = 'Running' FOR UPDATE",
        (ctx.job.id, ctx.worker_id),
    )
    if cur.fetchone() is None:
        raise LeaseLost()


def _event(cur: psycopg.Cursor[Any], ctx: Context, event_type: str, payload: dict[str, Any], origin: Origin = "Live") -> None:
    append_event(cur, project_id=ctx.project_id, incident_id=ctx.incident_id, investigation_id=ctx.investigation_id,
                 event_type=event_type, payload=payload, origin=origin)


def start_investigation(conn: psycopg.Connection[Any], ctx: Context, model_mode: str) -> None:
    with conn.transaction(), conn.cursor() as cur:
        _assert_lease(cur, ctx)
        cur.execute("UPDATE investigations SET status = 'Running' WHERE id = %s AND status IN ('Queued', 'Running')",
                    (ctx.investigation_id,))
        _event(cur, ctx, "investigation.started",
               {"attempt": ctx.job.attempts, "maxAttempts": ctx.job.max_attempts, "modelMode": model_mode})


def run_stage(conn: psycopg.Connection[Any], ctx: Context, agent: str, compute: Callable[[], TriageOutput]) -> str:
    """Run one agent stage, or reuse its result if an earlier attempt already finished it."""
    if time.monotonic() > ctx.deadline:
        raise NonRetryable("The job exceeded its time limit.")

    with conn.transaction(), conn.cursor() as cur:
        _assert_lease(cur, ctx)
        cur.execute(
            "SELECT id, status FROM agent_runs WHERE investigation_id = %s AND agent_name = %s ORDER BY started_at DESC LIMIT 1",
            (ctx.investigation_id, agent),
        )
        previous = cur.fetchone()
        if previous and previous["status"] in ("Completed", "Unavailable", "Failed"):
            return str(previous["status"]).lower()
        if previous and previous["status"] == "Running":
            cur.execute("UPDATE agent_runs SET status = 'Failed', completed_at = now(), error = %s WHERE id = %s",
                        ("Interrupted: the previous attempt stopped before this stage finished.", previous["id"]))
        run_id = uuid.uuid4()
        cur.execute(
            """INSERT INTO agent_runs (id, project_id, investigation_id, agent_name, status, started_at)
               VALUES (%s, %s, %s, %s, 'Running', now())""",
            (run_id, ctx.project_id, ctx.investigation_id, agent),
        )
        _event(cur, ctx, "agent.started", {"agent": agent, "agentRunId": str(run_id), "attempt": ctx.job.attempts})

    output = compute()
    data = output.model_dump(mode="json")
    status = data["status"]
    origin: Origin = "Recorded" if (data.get("modelCall") or {}).get("origin") == "Recorded" else "Live"
    error = "; ".join(data["errors"])[:1000] or None

    with conn.transaction(), conn.cursor() as cur:
        _assert_lease(cur, ctx)
        cur.execute(
            "UPDATE agent_runs SET status = %s, output = %s::jsonb, error = %s, completed_at = now() WHERE id = %s",
            (_RUN_STATUS[status], json.dumps(data), error, run_id),
        )
        _event(cur, ctx, f"agent.{status}", {
            "agent": agent,
            "agentRunId": str(run_id),
            "status": status,
            "summary": data["summary"],
            "limitations": data["limitations"][:5],
            "missingInformation": data["missingInformation"][:5],
            "modelOrigin": (data.get("modelCall") or {}).get("origin"),
        }, origin)
    return status


def build_graph(ctx: Context, conn: psycopg.Connection[Any], provider: ModelProvider, settings: Settings):  # noqa: ANN201
    def triage_node(state: GraphState) -> dict[str, list[str]]:
        run_stage(conn, ctx, TRIAGE, lambda: run_triage(
            ctx.triage_input, provider,
            max_output_tokens=settings.max_output_tokens, max_validation_retries=settings.max_validation_retries))
        return {"stages_run": [*state["stages_run"], TRIAGE]}

    graph = StateGraph(GraphState)
    graph.add_node(TRIAGE, triage_node)
    graph.add_edge(START, TRIAGE)
    graph.add_edge(TRIAGE, END)
    return graph.compile()


def finish(conn: psycopg.Connection[Any], ctx: Context, stages_run: list[str]) -> None:
    with conn.transaction(), conn.cursor() as cur:
        _assert_lease(cur, ctx)
        if not mark_succeeded(cur, ctx.job, ctx.worker_id):
            raise LeaseLost()
        cur.execute("UPDATE investigations SET status = 'Completed', completed_at = now() WHERE id = %s", (ctx.investigation_id,))
        _event(cur, ctx, "investigation.completed", {
            "stagesRun": stages_run,
            "stagesNotYetAvailable": NOT_YET_AVAILABLE,
            "note": "This worker version runs triage only. Evidence collection and root cause analysis are not available yet.",
        })


def process_job(conn: psycopg.Connection[Any], job: ClaimedJob, provider: ModelProvider, settings: Settings) -> str:
    """Returns "succeeded", "retry", "dead_lettered" or "lease_lost"."""

    def fail(message: str, retryable: bool) -> str:
        return record_failure(conn, job, settings.worker_id, message, retryable=retryable,
                              backoff_base=settings.retry_backoff_base_seconds,
                              backoff_max=settings.retry_backoff_max_seconds)

    try:
        ctx = load_context(conn, job, settings)
        start_investigation(conn, ctx, settings.model_mode)
        state = build_graph(ctx, conn, provider, settings).invoke(
            {"stages_run": []}, config={"recursion_limit": settings.max_graph_iterations})
        finish(conn, ctx, state["stages_run"])
        return "succeeded"
    except LeaseLost:
        return "lease_lost"
    except NonRetryable as ex:
        return fail(str(ex), retryable=False)
    except GraphRecursionError:
        return fail(f"The investigation graph exceeded its iteration limit ({settings.max_graph_iterations}).", retryable=False)
    except Exception as ex:  # noqa: BLE001 - unexpected errors are retried with backoff, then dead-lettered
        return fail(truncate(redact(f"{type(ex).__name__}: {ex}"), 1000), retryable=True)
