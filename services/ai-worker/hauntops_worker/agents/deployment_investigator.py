"""
Deployment investigator.

Reads CI/CD runs from the connected sources (GitHub Actions, GitLab CI, Azure Pipelines, Jenkins) from 24 hours before the
incident start to the end of the window. Deterministic: no model is called.

Kept as Deployment evidence, at most 10:
- the last 5 successful runs that ended before the start,
- every failed, cancelled or still running run in the hour before the start,
- the first run after the start.
"""

from __future__ import annotations

from datetime import datetime, timedelta
from typing import Any

from hauntops_worker.contracts.generated.deployment_investigator_output_schema import DeploymentInvestigatorOutput
from hauntops_worker.deployments.base import DeploymentRun, DeploymentSource
from hauntops_worker.evidence import EvidenceDraft
from hauntops_worker.logsources.base import SourceUnavailable, clean
from hauntops_worker.safety import truncate

AGENT_NAME = "deployment_investigator"
LOOKBACK = timedelta(hours=24)
RECENT = timedelta(hours=1)
MAX_RUNS_PER_SOURCE = 100
MAX_EVIDENCE = 10
LAST_SUCCESSES = 5
RELIABILITY_FINISHED = 0.9
RELIABILITY_RUNNING = 0.6
RELIABILITY_UNLISTED = 0.6  # a run on the default branch when no deployment pipelines are listed
UNLISTED_NOTE = (" Not confirmed to be a deployment: no deployment pipelines are listed for this source, so any successful run on "
                 "the default branch counts.")
LABELS = {"github-actions": "GitHub Actions", "gitlab-ci": "GitLab CI", "azure-pipelines": "Azure Pipelines", "jenkins": "Jenkins"}


def _ts(dt: datetime) -> str:
    return dt.isoformat(timespec="seconds")


def _label(run: DeploymentRun) -> str:
    return f"{run.provider} {run.pipeline} #{run.run_id}"


def _minutes(a: datetime, b: datetime) -> int:
    return int(abs((a - b).total_seconds()) // 60)


def select(runs: list[DeploymentRun], anchor: datetime) -> list[DeploymentRun]:
    placed = [r for r in runs if r.at is not None]
    before = sorted((r for r in placed if r.at <= anchor), key=lambda r: r.at, reverse=True)  # type: ignore[operator, arg-type, return-value]
    successes = [r for r in before if r.status == "succeeded" and r.finished_at is not None][:LAST_SUCCESSES]
    troubled = [r for r in before if r.status in ("failed", "cancelled", "running") and anchor - r.at <= RECENT]  # type: ignore[operator]
    after = sorted((r for r in placed if r.at > anchor), key=lambda r: r.at)[:1]  # type: ignore[operator, arg-type, return-value]
    chosen: dict[tuple[str, str, str], DeploymentRun] = {}
    for r in [*troubled, *successes, *after]:
        chosen.setdefault((r.provider, r.pipeline, r.run_id), r)
    return nearest(list(chosen.values()), anchor, MAX_EVIDENCE)


def nearest(runs: list[DeploymentRun], anchor: datetime, limit: int) -> list[DeploymentRun]:
    """The `limit` runs closest in time to the anchor, in time order: when something must be cut, it is the oldest."""
    closest = sorted(runs, key=lambda r: abs((r.at - anchor).total_seconds()))[:limit]  # type: ignore[operator]
    return sorted(closest, key=lambda r: r.at)  # type: ignore[arg-type, return-value]


def _clean(value: str | None) -> str | None:
    return clean(value) if value else value


def _evidence(raw: DeploymentRun, anchor: datetime) -> EvidenceDraft:
    # Every pulled string is cleaned: a NUL or lone surrogate would make PostgreSQL refuse the row and fail the job.
    run = DeploymentRun(clean(raw.provider), clean(raw.pipeline), clean(raw.run_id), raw.status, _clean(raw.commit), _clean(raw.branch),
                        raw.started_at, raw.finished_at, _clean(raw.url), raw.matched_by)
    at = run.at
    assert at is not None
    unlisted = run.matched_by == "default_branch"
    finished = run.finished_at is not None
    when = f"{'ended' if finished else 'started'} {_ts(at)}"
    relation = f"{_minutes(at, anchor)} minutes {'before' if at <= anchor else 'after'} the incident start"
    commit = f" at commit {run.commit[:10]}" if run.commit else ""
    return EvidenceDraft(
        type="Deployment", provider=AGENT_NAME,
        title=truncate(f"{_label(run)} {run.status} ({when}){commit}", 300),
        summary=truncate(f"{_label(run)} on {run.branch or 'an unknown branch'} {run.status}; {when}, {relation}.{commit and ' Commit ' + str(run.commit) + '.'}", 2000),
        reliability=RELIABILITY_UNLISTED if unlisted else RELIABILITY_FINISHED if finished else RELIABILITY_RUNNING,
        reliability_notes=(f"Recorded by {run.provider}." + ("" if finished else " The run had not finished when it was read.")
                           + (UNLISTED_NOTE if unlisted else "")),
        origin="Live", source_ref=run.url or f"{run.provider}/{run.pipeline}/{run.run_id}", occurred_at=at,
        excerpt=None,
        metadata={"kind": "deployment_run", "provider": run.provider, "pipeline": run.pipeline, "runId": run.run_id, "status": run.status,
                  "commit": run.commit, "branch": run.branch, "startedAt": _ts(run.started_at) if run.started_at else None,
                  "finishedAt": _ts(run.finished_at) if run.finished_at else None, "url": run.url, "matchedBy": run.matched_by},
    )


def investigate(
    sources: list[DeploymentSource], *, window_start: datetime, window_end: datetime, anchor: datetime | None, open_notes: list[str],
) -> tuple[DeploymentInvestigatorOutput, list[EvidenceDraft]]:
    if anchor is None or not window_start <= anchor <= window_end:
        anchor = window_start
    read_start = anchor - LOOKBACK
    base: dict[str, Any] = {"schemaVersion": 1, "agent": AGENT_NAME, "timeWindow": {"start": read_start, "end": window_end},
                            "anchor": anchor, "complete": False}
    if not sources:
        reason = "No CI/CD source is connected to this project. Connect GitHub Actions, GitLab CI, Azure Pipelines or Jenkins on the Integrations page."
        return DeploymentInvestigatorOutput.model_validate({
            **base, "status": "unavailable", "summary": "No deployment records were read.", "findings": [], "evidenceIds": [],
            "missingInformation": ["Deployment records (CI/CD) for the day before the incident."],
            "limitations": [reason, *open_notes][:20], "errors": [], "sources": []}), []

    limitations = list(open_notes)
    failed = truncated = False
    errors: list[str] = []
    findings: list[str] = []
    everything: list[DeploymentRun] = []
    summaries: list[dict[str, Any]] = []
    for source in sources:
        label = LABELS.get(source.name, source.name)
        try:
            runs = source.runs(read_start, window_end, MAX_RUNS_PER_SOURCE)
        except SourceUnavailable as ex:
            failed = True
            limitations.append(truncate(f"{label} was not read: {ex}", 1000))
            errors.append(truncate(f"{label}: {ex}", 1000))
            continue
        except Exception as ex:  # noqa: BLE001 - an answer of an unexpected shape is a limitation, never a failed job
            failed = True
            limitations.append(f"{label} was not read: its answer could not be used ({type(ex).__name__}).")
            errors.append(f"{label}: its answer could not be used ({type(ex).__name__}).")
            continue
        if getattr(source, "truncated", False):
            truncated = True
            limitations.append(f"{label} held more runs than one page ({MAX_RUNS_PER_SOURCE}) for the window; some were not read.")
        kept = select(runs, anchor)
        summaries.append({"name": label, "runs": len(runs), "kept": len(kept)})
        everything.extend(kept)

    if not summaries:
        return DeploymentInvestigatorOutput.model_validate({
            **base, "status": "failed", "summary": "No connected CI/CD source could be read.", "findings": [], "evidenceIds": [],
            "missingInformation": ["Deployment records (CI/CD) for the day before the incident."], "limitations": limitations[:20],
            "errors": errors[:20], "sources": []}), []

    # Each source keeps its own runs (see select); the combined list is ordered by time.
    chosen = nearest(list({(r.provider, r.pipeline, r.run_id): r for r in everything}.values()), anchor, MAX_EVIDENCE * 2)
    evidence = [_evidence(r, anchor) for r in chosen]
    last_ok = max((r for r in chosen if r.status == "succeeded" and r.at and r.at <= anchor), key=lambda r: r.at, default=None)  # type: ignore[arg-type, return-value]
    if last_ok is not None:
        commit = f" (commit {last_ok.commit[:10]})" if last_ok.commit else ""
        findings.append(truncate(f"Last successful run before the incident: {_label(last_ok)} ended {_ts(last_ok.at)}, "  # type: ignore[arg-type]
                                 f"{_minutes(last_ok.at, anchor)} minutes before the start{commit}.", 1000))  # type: ignore[arg-type]
    else:
        findings.append("No successful run in the 24 hours before the incident start was found in the connected sources.")
    for r in chosen:
        if r.status in ("failed", "cancelled", "running") and r.at and r.at <= anchor:
            findings.append(truncate(f"{_label(r)} {r.status} {_minutes(r.at, anchor)} minutes before the start.", 1000))
    if any(r.status == "running" for r in chosen):
        limitations.append("Some runs had not finished when they were read.")
    summary = f"Read {sum(s['runs'] for s in summaries)} CI/CD runs from {len(summaries)} source(s); kept {len(evidence)} around the incident start."
    return DeploymentInvestigatorOutput.model_validate({
        **base, "status": "completed", "summary": summary, "findings": findings[:20], "evidenceIds": [e.id for e in evidence],
        "missingInformation": [], "limitations": limitations[:20], "errors": [], "sources": summaries,
        "complete": not (failed or truncated or open_notes)}), evidence
