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
from dataclasses import dataclass, field
from datetime import UTC, datetime
from typing import Any, TypedDict

import psycopg
from langgraph.errors import GraphRecursionError
from langgraph.graph import END, START, StateGraph
from pydantic import BaseModel, ValidationError

from hauntops_worker.agents.analyst_critic import AGENT_NAME as ANALYST
from hauntops_worker.agents.analyst_critic import Draft, EvidenceRow, PriorErrors, analyse
from hauntops_worker.agents.code_investigator import AGENT_NAME as CODE
from hauntops_worker.agents.code_investigator import LogSource
from hauntops_worker.agents.code_investigator import investigate as investigate_code
from hauntops_worker.agents.deployment_investigator import AGENT_NAME as DEPLOYMENTS
from hauntops_worker.agents.deployment_investigator import investigate as investigate_deployments
from hauntops_worker.agents.log_investigator import AGENT_NAME as LOGS
from hauntops_worker.agents.log_investigator import MAX_RECORDS as MAX_LOG_RECORDS
from hauntops_worker.agents.log_investigator import LogRow, fingerprint
from hauntops_worker.agents.log_investigator import investigate as investigate_logs
from hauntops_worker.agents.metrics_investigator import AGENT_NAME as METRICS
from hauntops_worker.agents.metrics_investigator import investigate as investigate_metrics
from hauntops_worker.agents.report import AGENT_NAME as REPORT
from hauntops_worker.agents.report import IncidentInfo, SimilarIncident
from hauntops_worker.agents.report import build as build_report
from hauntops_worker.agents.test_runner import AGENT_NAME as TESTS
from hauntops_worker.agents.test_runner import RunRecord
from hauntops_worker.agents.test_runner import investigate as run_tests
from hauntops_worker.agents.triage import AGENT_NAME as TRIAGE
from hauntops_worker.agents.triage import TriageInput, run_triage
from hauntops_worker.config import Settings
from hauntops_worker.contracts.generated.investigation_job_payload_schema import InvestigationJobPayload
from hauntops_worker.db import Origin, append_event
from hauntops_worker.deployments import open_deployment_sources
from hauntops_worker.evidence import EvidenceDraft, insert_evidence
from hauntops_worker.jobs import ClaimedJob, mark_succeeded, record_failure
from hauntops_worker.logsources import LogPuller, SourceUnavailable, open_log_pullers
from hauntops_worker.logsources.base import clean, record_id
from hauntops_worker.metrics.prometheus import open_prometheus
from hauntops_worker.models import ModelProvider, ModelRequest, ModelResult
from hauntops_worker.models.stored import mode_of
from hauntops_worker.repos import open_repository
from hauntops_worker.safety import redact, truncate
from hauntops_worker.sandbox_client import SandboxClient
from hauntops_worker.secrets import config_for, credentials_for, load_key

# Stages from the investigation plan that this worker version does not run yet. Reported, not hidden.
NOT_YET_AVAILABLE: list[str] = []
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


class GraphState(TypedDict, total=False):
    stages_run: list[str]
    time_window: dict[str, str]
    code_output: dict[str, Any]
    tests_output: dict[str, Any]
    deployments_output: dict[str, Any]
    analyst_output: dict[str, Any]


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
            SELECT i.title, i.description, i.severity, i.occurred_at, i.created_at, s.name AS service_name,
                   s.previous_names AS service_previous_names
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
            reported_service_previous_names=tuple(incident["service_previous_names"] or ()),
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
    # The label follows the model this worker actually uses, which can differ from the mode when the job was queued
    # (for example after the model settings changed in between).
    origin = "Recorded" if model_mode == "replay" else "Live"
    with conn.transaction(), conn.cursor() as cur:
        _assert_lease(cur, ctx)
        cur.execute("UPDATE investigations SET status = 'Running', model_origin = %s WHERE id = %s AND status IN ('Queued', 'Running')",
                    (origin, ctx.investigation_id))
        _event(cur, ctx, "investigation.started",
               {"attempt": ctx.job.attempts, "maxAttempts": ctx.job.max_attempts, "modelMode": model_mode})


@dataclass(frozen=True)
class StageResult:
    output: BaseModel
    evidence: list[EvidenceDraft] = field(default_factory=list)
    # Labels the agent's terminal event: Recorded for replayed model output, Demo when it summarises demo data.
    origin: Origin = "Live"
    # Extra rows written in the same transaction as the evidence (for example hypotheses that cite it).
    write_extra: Callable[[psycopg.Cursor[Any]], None] | None = None


def run_stage(conn: psycopg.Connection[Any], ctx: Context, agent: str, compute: Callable[[], StageResult]) -> dict[str, Any]:
    """
    Run one agent stage, or reuse its stored output if an earlier attempt already finished it.
    The stage's evidence, output and terminal event are committed together, so a crash mid-stage leaves nothing half-written.
    """
    # The time limit stops evidence gathering. Analysis and report still run, or everything gathered would be lost.
    if agent not in (ANALYST, REPORT) and time.monotonic() > ctx.deadline:
        raise NonRetryable("The job exceeded its time limit.")

    with conn.transaction(), conn.cursor() as cur:
        _assert_lease(cur, ctx)
        cur.execute(
            "SELECT id, status, output FROM agent_runs WHERE investigation_id = %s AND agent_name = %s ORDER BY started_at DESC LIMIT 1",
            (ctx.investigation_id, agent),
        )
        previous = cur.fetchone()
        if previous and previous["status"] in ("Completed", "Unavailable", "Failed") and previous["output"] is not None:
            return dict(previous["output"])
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

    result = compute()
    data = result.output.model_dump(mode="json")
    status = data["status"]
    if sorted(str(e.id) for e in result.evidence) != sorted(data["evidenceIds"]):
        raise NonRetryable(f"Stage {agent} cited evidence ids that it did not produce.")
    error = "; ".join(data["errors"])[:1000] or None

    with conn.transaction(), conn.cursor() as cur:
        _assert_lease(cur, ctx)
        insert_evidence(cur, project_id=ctx.project_id, incident_id=ctx.incident_id,
                        investigation_id=ctx.investigation_id, drafts=result.evidence)
        if result.write_extra is not None:
            result.write_extra(cur)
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
            "evidenceCount": len(result.evidence),
        }, result.origin)
    return data


MAX_PULLED_PER_SOURCE = 5_000


@dataclass(frozen=True)
class PullOutcome:
    notes: list[str]  # limitations: sources that could not be read, or were cut at the record limit
    sources_read: list[str]  # names of the sources that answered (log_records.source)


def _services_to_pull(ctx: Context) -> list[str]:
    t = ctx.triage_input
    return [t.reported_service, *t.reported_service_previous_names] if t.reported_service else list(t.service_names)


def pull_logs(conn: psycopg.Connection[Any], ctx: Context, start: datetime, end: datetime,
              open_pullers: Callable[[], tuple[list[LogPuller], list[str]]]) -> PullOutcome:
    """
    Reads the window's records from every connected log source into log_records (pulled = true), so the log
    investigator and later stages treat them like pushed records. A record already stored from an earlier pull is
    skipped. A source that cannot be read becomes a note; nothing is guessed in its place.
    """
    pullers, notes = open_pullers()
    notes = list(notes)
    read: list[str] = []
    services = _services_to_pull(ctx)
    for puller in pullers:
        if time.monotonic() > ctx.deadline:
            notes.append(f"{_label(puller.name)} was not read: the investigation reached its time limit.")
            continue
        try:
            result = puller.pull(start, end, services, MAX_PULLED_PER_SOURCE)
        except SourceUnavailable as ex:
            notes.append(f"{_label(puller.name)} was not read: {ex}")
            continue
        except Exception as ex:  # noqa: BLE001 - an answer of an unexpected shape is a limitation, never a failed job
            notes.append(f"{_label(puller.name)} was not read: its answer could not be used ({type(ex).__name__}).")
            continue
        read.append(result.source)
        notes.extend(result.notes)
        if result.truncated:
            notes.append(f"{_label(puller.name)} held more than {MAX_PULLED_PER_SOURCE} records for the window; the oldest "
                         f"{MAX_PULLED_PER_SOURCE} were read.")
        with conn.transaction(), conn.cursor() as cur:
            _assert_lease(cur, ctx)
            for r in result.records:
                cur.execute(
                    """INSERT INTO log_records (id, project_id, source, source_record_id, logged_at, level, service, message, request_id,
                                                trace_id, attributes, origin, ingested_at, pulled)
                       VALUES (%s, %s, %s, %s, %s, %s, %s, %s, %s, NULL, '{}'::jsonb, 'Live', now(), true)
                       ON CONFLICT (project_id, source, source_record_id) WHERE source_record_id IS NOT NULL DO NOTHING""",
                    (uuid.uuid4(), ctx.project_id, result.source, _stored_id(r.source_record_id), r.logged_at, r.level,
                     truncate(clean(r.service), 200) or "unknown", truncate(clean(r.message), 8000),
                     truncate(clean(r.request_id), 200) or None if r.request_id else None),
                )
    return PullOutcome(notes, read)


def _stored_id(value: str) -> str:
    """Fits the 200-character column without two ids collapsing into one by being cut."""
    value = clean(value)
    return value if len(value) <= 200 else record_id(value)


def _label(name: str) -> str:
    return {"loki": "Loki", "elastic": "Elastic", "azure-monitor": "Azure Monitor"}.get(name, name)


def load_log_rows(conn: psycopg.Connection[Any], ctx: Context, start: datetime, end: datetime) -> tuple[list[LogRow], bool, bool]:
    """
    Rows inside the window for this project only. Returns (rows, project_has_logs, truncated), oldest first.

    When the window holds more than MAX_LOG_RECORDS, the ones kept are the ones most likely to matter: records of the
    reported service first, then warnings and worse, then those closest to when the incident started (or to the end of
    the window when no start time was given). Without that order a busy service's info logs would push out the evidence.
    """
    reported = ctx.triage_input.reported_service
    service_names = [reported, *ctx.triage_input.reported_service_previous_names] if reported else []
    anchor = ctx.triage_input.occurred_at or end
    with conn.transaction(), conn.cursor() as cur:
        cur.execute("SELECT EXISTS (SELECT 1 FROM log_records WHERE project_id = %s) AS has_logs, "
                    "EXISTS (SELECT 1 FROM log_records WHERE project_id = %s AND NOT pulled) AS has_pushed", (ctx.project_id, ctx.project_id))
        found = cur.fetchone()
        has_logs, has_pushed = bool(found["has_logs"]), bool(found["has_pushed"])  # type: ignore[index]
        if not has_logs:
            return [], False, False
        cur.execute(
            """
            SELECT id, logged_at, level, service, message, request_id, source, source_record_id, origin, pulled
            FROM log_records
            WHERE project_id = %s AND logged_at >= %s AND logged_at <= %s
            ORDER BY (service = ANY(%s)) DESC NULLS LAST,
                     (level IN ('Warn', 'Error', 'Fatal')) DESC,
                     abs(extract(epoch FROM logged_at - %s)) ASC,
                     id
            LIMIT %s
            """,
            (ctx.project_id, start, end, service_names, anchor, MAX_LOG_RECORDS + 1),
        )
        fetched = cur.fetchall()
    kept = sorted(fetched[:MAX_LOG_RECORDS], key=lambda r: (r["logged_at"], str(r["id"])))
    rows = [LogRow(id=str(r["id"]), logged_at=r["logged_at"], level=r["level"], service=r["service"], message=r["message"],
                   request_id=r["request_id"], source=r["source"], source_record_id=r["source_record_id"], origin=r["origin"],
                   pulled=r["pulled"])
            for r in kept]
    # "Has logs" means pushed logs: pulled records only exist because a source was read, which the caller knows.
    return rows, has_pushed, len(fetched) > MAX_LOG_RECORDS


def load_log_sources(conn: psycopg.Connection[Any], ctx: Context) -> list[LogSource]:
    """This investigation's log evidence, with the raw messages of the records each item cites. Project-scoped."""
    with conn.transaction(), conn.cursor() as cur:
        cur.execute(
            """SELECT id, origin, metadata FROM evidence
               WHERE investigation_id = %s AND project_id = %s AND type = 'Log'
               ORDER BY (metadata->>'rank')::int NULLS LAST, collected_at""",
            (ctx.investigation_id, ctx.project_id),
        )
        rows = cur.fetchall()
        sources: list[LogSource] = []
        for r in rows:
            ids = [i for i in (r["metadata"] or {}).get("recordIds", []) if isinstance(i, str)]
            messages: list[str] = []
            if ids:
                cur.execute("SELECT message FROM log_records WHERE project_id = %s AND id = ANY(%s::uuid[]) ORDER BY logged_at",
                            (ctx.project_id, ids))
                messages = [m["message"] for m in cur.fetchall()]
            sources.append(LogSource(evidence_id=str(r["id"]), origin=r["origin"], messages=messages))
    return sources


_TEST_RUN_STATUS = {"passed": "Passed", "failed": "Failed", "error": "Error", "timed_out": "TimedOut",
                    "rejected": "Rejected", "unreachable": "Unreachable"}


def store_test_run(conn: psycopg.Connection[Any], ctx: Context, record: RunRecord, origin: Origin) -> None:
    """Persist one sandbox execution as soon as it ends, so a later failure in the stage cannot hide that it ran."""
    r = record.result
    tests = r.tests if r else None
    with conn.transaction(), conn.cursor() as cur:
        _assert_lease(cur, ctx)
        cur.execute(
            """INSERT INTO test_runs (id, project_id, investigation_id, commit_sha, role, runner, target, status, exit_code,
                                      duration_ms, passed, failed, skipped, total, failed_tests, output_tail, limitations,
                                      origin, created_at)
               VALUES (%s, %s, %s, %s, %s, %s, %s, %s, %s, %s, %s, %s, %s, %s, %s::jsonb, %s, %s::jsonb, %s, now())""",
            (record.id, ctx.project_id, ctx.investigation_id, record.commit, record.role, record.plan.runner, record.plan.target,
             _TEST_RUN_STATUS[record.status], r.exit_code if r else None, r.duration_ms if r else 0,
             tests.passed if tests else None, tests.failed if tests else None, tests.skipped if tests else None,
             tests.total if tests else None, json.dumps(r.failed_tests if r else []),
             truncate(redact(r.output_tail if r else (record.error or "")), 20000),
             json.dumps([redact(x) for x in (r.limitations if r else [record.error or ""])]), origin),
        )


def load_evidence_rows(conn: psycopg.Connection[Any], ctx: Context) -> list[EvidenceRow]:
    with conn.transaction(), conn.cursor() as cur:
        cur.execute(
            """SELECT id, type, provider, title, reliability, origin, occurred_at, metadata FROM evidence
               WHERE investigation_id = %s AND project_id = %s ORDER BY collected_at, id""",
            (ctx.investigation_id, ctx.project_id),
        )
        return [EvidenceRow(str(r["id"]), r["type"], r["provider"], r["title"], float(r["reliability"]), r["origin"],
                            r["occurred_at"], dict(r["metadata"] or {})) for r in cur.fetchall()]


def errors_before(conn: psycopg.Connection[Any], ctx: Context, service: str, pattern: str, start: datetime, end: datetime) -> PriorErrors:
    """Targeted, bounded log query for the analyst: this project and service only, at most 5000 records."""
    with conn.transaction(), conn.cursor() as cur:
        # Pushed records only: pulled records cover just the investigation window, so counting them would claim a
        # quiet day before the commit that was never read.
        cur.execute("SELECT count(*) AS n FROM log_records WHERE project_id = %s AND service = %s AND logged_at >= %s AND logged_at < %s "
                    "AND NOT pulled", (ctx.project_id, service, start, end))
        total = int(cur.fetchone()["n"])  # type: ignore[index]
        cur.execute(
            """SELECT id, message, logged_at FROM log_records
               WHERE project_id = %s AND service = %s AND level IN ('Error', 'Fatal') AND logged_at >= %s AND logged_at < %s
                 AND NOT pulled
               ORDER BY logged_at LIMIT 5000""",
            (ctx.project_id, service, start, end),
        )
        rows = cur.fetchall()
    matching = [{"id": str(r["id"]), "loggedAt": r["logged_at"].isoformat()} for r in rows if fingerprint(r["message"]) == pattern]
    return PriorErrors(records_in_window=total, matching=matching)


def write_hypotheses(cur: psycopg.Cursor[Any], ctx: Context, drafts: list[Draft], origin: Origin) -> None:
    for rank, d in enumerate(drafts, start=1):
        cur.execute(
            """INSERT INTO hypotheses (id, project_id, investigation_id, rank, kind, explanation, investigative_score, score_rationale,
                                       status, affected_services, verification_plan, critique, missing_evidence, origin)
               VALUES (%s, %s, %s, %s, %s, %s, %s, %s, %s, %s::jsonb, %s::jsonb, %s::jsonb, %s::jsonb, %s)""",
            (d.id, ctx.project_id, ctx.investigation_id, rank, d.kind, d.explanation, d.score, d.rationale(), d.status,
             json.dumps(d.services), json.dumps(d.plan), json.dumps(d.critique[:10]), json.dumps(list(dict.fromkeys(d.missing))[:10]),
             origin),
        )
        links = {e.id: "Supporting" for e in d.supporting} | {e.id: "Contradicting" for e in d.contradicting}
        for evidence_id, relation in links.items():
            cur.execute("INSERT INTO hypothesis_evidence (hypothesis_id, evidence_id, relation) VALUES (%s, %s, %s)",
                        (d.id, evidence_id, relation))


def load_report_inputs(conn: psycopg.Connection[Any], ctx: Context) -> dict[str, Any]:
    """Everything the report cites, all scoped to this investigation and project."""
    with conn.transaction(), conn.cursor() as cur:
        cur.execute("SELECT id, source_ref FROM evidence WHERE investigation_id = %s AND project_id = %s", (ctx.investigation_id, ctx.project_id))
        source_refs = {str(r["id"]): r["source_ref"] for r in cur.fetchall()}
        cur.execute("""SELECT DISTINCT ON (agent_name) agent_name, output FROM agent_runs
                       WHERE investigation_id = %s AND project_id = %s AND output IS NOT NULL
                       ORDER BY agent_name, started_at DESC""", (ctx.investigation_id, ctx.project_id))
        outputs = {r["agent_name"]: dict(r["output"]) for r in cur.fetchall()}
        cur.execute("""SELECT role, commit_sha, runner, status, passed, failed FROM test_runs
                       WHERE investigation_id = %s AND project_id = %s ORDER BY created_at""", (ctx.investigation_id, ctx.project_id))
        test_runs = [dict(r) for r in cur.fetchall()]
        # Similar resolved incidents of this project: any shared word counts (OR query), best matches first.
        cur.execute(
            """SELECT id, title, resolved_at, resolution_note, origin FROM incidents,
                      (SELECT replace(plainto_tsquery('english', %s)::text, '&', '|')::tsquery AS q) s
               WHERE project_id = %s AND id <> %s AND status = 'Resolved' AND s.q::text <> '' AND search_vector @@ s.q
               ORDER BY ts_rank(search_vector, s.q) DESC, resolved_at DESC NULLS LAST LIMIT 3""",
            (f"{ctx.triage_input.title} {ctx.triage_input.description[:500]}", ctx.project_id, ctx.incident_id),
        )
        similar = [SimilarIncident(str(r["id"]), r["title"], r["resolved_at"], r["resolution_note"], r["origin"]) for r in cur.fetchall()]
    return {"source_refs": source_refs, "outputs": outputs, "test_runs": test_runs, "similar": similar}


def write_report(cur: psycopg.Cursor[Any], ctx: Context, report_id: uuid.UUID, content: dict[str, Any], markdown: str, origin: Origin) -> None:
    cur.execute(
        """INSERT INTO incident_reports (id, project_id, incident_id, investigation_id, markdown, content, origin, created_at)
           VALUES (%s, %s, %s, %s, %s, %s::jsonb, %s, now())""",
        (report_id, ctx.project_id, ctx.incident_id, ctx.investigation_id, markdown, json.dumps(content), origin),
    )
    _event(cur, ctx, "report.generated", {"reportId": str(report_id), "headline": content["headline"][:500]}, origin)


def load_repository(conn: psycopg.Connection[Any], ctx: Context) -> dict[str, Any]:
    with conn.transaction(), conn.cursor() as cur:
        cur.execute("SELECT repository_kind, repository_url, default_branch, origin FROM projects WHERE id = %s", (ctx.project_id,))
        row = cur.fetchone()
    if row is None:
        raise NonRetryable("The project for this job no longer exists.")
    return dict(row)


class MeteredProvider:
    """Keeps every answer a stage received, so each live call leaves one model_usage row."""

    def __init__(self, inner: ModelProvider) -> None:
        self._inner = inner
        self.calls: list[ModelResult] = []

    def complete(self, request: ModelRequest) -> ModelResult:
        result = self._inner.complete(request)
        self.calls.append(result)
        return result


def write_usage(cur: psycopg.Cursor[Any], ctx: Context, agent: str, calls: list[ModelResult]) -> None:
    """One row per live call (replayed runs cost nothing), written with the stage's output."""
    for r in calls:
        if r.origin != "Live":
            continue
        cur.execute(
            """INSERT INTO model_usage (id, project_id, investigation_id, agent, provider, model, profile_name, input_tokens,
                                        output_tokens, cost, created_at)
               VALUES (%s, %s, %s, %s, %s, %s, %s, %s, %s, %s, now())""",
            (uuid.uuid4(), ctx.project_id, ctx.investigation_id, agent, r.provider[:50], r.model[:200],
             r.profile_name[:100] if r.profile_name else None, r.input_tokens, r.output_tokens, r.cost))


def build_graph(ctx: Context, conn: psycopg.Connection[Any], provider: ModelProvider, settings: Settings):
    key = load_key(settings.encryption_key.get_secret_value() if settings.encryption_key else None)

    def triage_node(state: GraphState) -> dict[str, Any]:
        def compute() -> StageResult:
            metered = MeteredProvider(provider)
            output = run_triage(ctx.triage_input, metered, max_output_tokens=settings.max_output_tokens,
                                max_validation_retries=settings.max_validation_retries)
            replayed = output.modelCall is not None and output.modelCall.origin.value == "Recorded"
            return StageResult(output, origin="Recorded" if replayed else "Live",
                               write_extra=lambda cur: write_usage(cur, ctx, TRIAGE, metered.calls))

        data = run_stage(conn, ctx, TRIAGE, compute)
        return {"stages_run": [*state["stages_run"], TRIAGE], "time_window": data["timeWindow"]}

    def log_node(state: GraphState) -> dict[str, Any]:
        window = state["time_window"]
        start, end = datetime.fromisoformat(window["start"]), datetime.fromisoformat(window["end"])

        def compute() -> StageResult:
            pulled = pull_logs(conn, ctx, start, end, lambda: open_log_pullers(conn, ctx.project_id, key, settings.allow_private_hosts))
            rows, has_logs, truncated = load_log_rows(conn, ctx, start, end)
            output, evidence = investigate_logs(rows, window_start=start, window_end=end, project_id=str(ctx.project_id),
                                                project_has_logs=has_logs, truncated=truncated, pull_notes=pulled.notes,
                                                sources_read=pulled.sources_read)
            demo = any(e.origin == "Demo" for e in evidence) or any(r.origin == "Demo" for r in rows)
            return StageResult(output, evidence, origin="Demo" if demo else "Live")

        run_stage(conn, ctx, LOGS, compute)
        return {"stages_run": [*state["stages_run"], LOGS]}

    def metrics_node(state: GraphState) -> dict[str, Any]:
        window = state["time_window"]
        start, end = datetime.fromisoformat(window["start"]), datetime.fromisoformat(window["end"])

        def compute() -> StageResult:
            client, queries, note = open_prometheus(conn, ctx.project_id, key, settings.allow_private_hosts)
            output, evidence = investigate_metrics(client, queries, _services_to_pull(ctx), window_start=start, window_end=end,
                                                   anchor=ctx.triage_input.occurred_at, open_note=note)
            return StageResult(output, evidence)

        run_stage(conn, ctx, METRICS, compute)
        return {"stages_run": [*state["stages_run"], METRICS]}

    def deployment_node(state: GraphState) -> dict[str, Any]:
        window = state["time_window"]
        start, end = datetime.fromisoformat(window["start"]), datetime.fromisoformat(window["end"])

        def compute() -> StageResult:
            sources, notes = open_deployment_sources(conn, ctx.project_id, key, settings.allow_private_hosts, settings.github_api_base)
            output, evidence = investigate_deployments(sources, window_start=start, window_end=end, anchor=ctx.triage_input.occurred_at,
                                                       open_notes=notes)
            return StageResult(output, evidence)

        data = run_stage(conn, ctx, DEPLOYMENTS, compute)
        return {"stages_run": [*state["stages_run"], DEPLOYMENTS], "deployments_output": data}

    def code_node(state: GraphState) -> dict[str, Any]:
        window = state["time_window"]
        incident_at = ctx.triage_input.occurred_at or ctx.triage_input.received_at

        def compute() -> StageResult:
            project = load_repository(conn, ctx)
            output, evidence = investigate_code(
                lambda: open_repository(project["repository_kind"], project["repository_url"], settings.repos_root,
                                        credentials_for(conn, ctx.project_id, key), settings.github_api_base,
                                        settings.allow_private_hosts, config_for(conn, ctx.project_id)),
                branch=project["default_branch"], incident_at=incident_at, window_end=datetime.fromisoformat(window["end"]),
                logs=load_log_sources(conn, ctx), project_origin=project["origin"])
            demo = any(e.origin == "Demo" for e in evidence)
            return StageResult(output, evidence, origin="Demo" if demo else "Live")

        data = run_stage(conn, ctx, CODE, compute)
        return {"stages_run": [*state["stages_run"], CODE], "code_output": data}

    def test_node(state: GraphState) -> dict[str, Any]:
        def compute() -> StageResult:
            project = load_repository(conn, ctx)
            sandbox = SandboxClient(settings.sandbox_url, settings.sandbox_timeout_seconds) if settings.sandbox_url else None
            output, evidence = run_tests(
                lambda: open_repository(project["repository_kind"], project["repository_url"], settings.repos_root,
                                        credentials_for(conn, ctx.project_id, key), settings.github_api_base,
                                        settings.allow_private_hosts, config_for(conn, ctx.project_id)),
                code_output=state.get("code_output") or {}, run_sandbox=sandbox.run if sandbox else None,
                store_run=lambda record, origin: store_test_run(conn, ctx, record, origin), logs=load_log_sources(conn, ctx),
                project_origin=project["origin"])
            demo = any(e.origin == "Demo" for e in evidence)
            return StageResult(output, evidence, origin="Demo" if demo else "Live")

        data = run_stage(conn, ctx, TESTS, compute)
        return {"stages_run": [*state["stages_run"], TESTS], "tests_output": data}

    def analyst_node(state: GraphState) -> dict[str, Any]:
        def compute() -> StageResult:
            rows = load_evidence_rows(conn, ctx)
            output, evidence, drafts = analyse(
                rows, code_output=state.get("code_output") or {}, tests_output=state.get("tests_output") or {},
                errors_before=lambda service, pattern, start, end: errors_before(conn, ctx, service, pattern, start, end),
                incident_at=ctx.triage_input.occurred_at, deployments_output=state.get("deployments_output") or {})
            demo = any(r.origin == "Demo" for r in rows)
            origin: Origin = "Demo" if demo else "Live"
            return StageResult(output, evidence, origin=origin,
                               write_extra=lambda cur: write_hypotheses(cur, ctx, drafts, origin))

        data = run_stage(conn, ctx, ANALYST, compute)
        return {"stages_run": [*state["stages_run"], ANALYST], "analyst_output": data}

    def report_node(state: GraphState) -> dict[str, Any]:
        def compute() -> StageResult:
            inputs = load_report_inputs(conn, ctx)
            t = ctx.triage_input
            output, content, markdown = build_report(
                IncidentInfo(ctx.incident_id, ctx.investigation_id, t.title, t.severity, t.occurred_at, t.received_at),
                evidence=load_evidence_rows(conn, ctx), source_refs=inputs["source_refs"],
                analyst_output=state.get("analyst_output") or inputs["outputs"].get(ANALYST) or {},
                stage_outputs=inputs["outputs"], test_runs=inputs["test_runs"], similar=inputs["similar"], now=datetime.now(UTC))
            report_id = uuid.uuid4()
            output = output.model_copy(update={"reportId": report_id})
            data = content.model_dump(mode="json")
            origin: Origin = "Demo" if data["origin"] == "Demo" else "Live"
            return StageResult(output, [], origin=origin,
                               write_extra=lambda cur: write_report(cur, ctx, report_id, data, markdown, origin))

        run_stage(conn, ctx, REPORT, compute)
        return {"stages_run": [*state["stages_run"], REPORT]}

    graph = StateGraph(GraphState)
    graph.add_node(TRIAGE, triage_node)
    graph.add_node(LOGS, log_node)
    graph.add_node(METRICS, metrics_node)
    graph.add_node(DEPLOYMENTS, deployment_node)
    graph.add_node(CODE, code_node)
    graph.add_node(TESTS, test_node)
    graph.add_node(ANALYST, analyst_node)
    graph.add_node(REPORT, report_node)
    graph.add_edge(START, TRIAGE)
    graph.add_edge(TRIAGE, LOGS)
    graph.add_edge(LOGS, METRICS)
    graph.add_edge(METRICS, DEPLOYMENTS)
    graph.add_edge(DEPLOYMENTS, CODE)
    graph.add_edge(CODE, TESTS)
    graph.add_edge(TESTS, ANALYST)
    graph.add_edge(ANALYST, REPORT)
    graph.add_edge(REPORT, END)
    return graph.compile()


def finish(conn: psycopg.Connection[Any], ctx: Context, stages_run: list[str]) -> None:
    with conn.transaction(), conn.cursor() as cur:
        _assert_lease(cur, ctx)
        if not mark_succeeded(cur, ctx.job, ctx.worker_id):
            raise LeaseLost()
        cur.execute("UPDATE investigations SET status = 'Completed', completed_at = now() WHERE id = %s", (ctx.investigation_id,))
        # The investigation is over; the incident waits for a person to resolve it.
        cur.execute("UPDATE incidents SET status = 'Open' WHERE id = %s AND status = 'Investigating'", (ctx.incident_id,))
        _event(cur, ctx, "investigation.completed", {
            "stagesRun": stages_run,
            "stagesNotYetAvailable": NOT_YET_AVAILABLE,
            "note": "All investigation stages ran. Stages without a data source say so in their own events.",
        })

def process_job(conn: psycopg.Connection[Any], job: ClaimedJob, provider: ModelProvider, settings: Settings) -> str:
    """Returns "succeeded", "retry", "dead_lettered" or "lease_lost"."""

    def fail(message: str, retryable: bool) -> str:
        return record_failure(conn, job, settings.worker_id, message, retryable=retryable,
                              backoff_base=settings.retry_backoff_base_seconds,
                              backoff_max=settings.retry_backoff_max_seconds)

    try:
        ctx = load_context(conn, job, settings)
        start_investigation(conn, ctx, mode_of(provider))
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
