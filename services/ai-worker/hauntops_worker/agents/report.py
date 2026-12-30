"""
Report stage.

Assembles the incident report from stored records only: evidence, hypotheses, test runs and earlier stage
outputs. No model writes it, so every statement can be traced: facts cite evidence references (E1, E2, ...),
and everything not established is listed under unknowns. Similar resolved incidents come from full-text search
and are presented as hints, never as evidence.
"""

from __future__ import annotations

import uuid
from dataclasses import dataclass
from datetime import datetime
from typing import Any

from hauntops_worker.agents.analyst_critic import EvidenceRow
from hauntops_worker.contracts.generated.incident_report_schema import IncidentReport
from hauntops_worker.contracts.generated.report_output_schema import ReportOutput
from hauntops_worker.safety import truncate

AGENT_NAME = "report"
MAX_FACTS = 8
KIND_LABELS = {"code_change": "Code change", "other_change": "Other change", "deployment": "Release",
               "outside_repository": "Outside the repository"}


@dataclass(frozen=True)
class IncidentInfo:
    id: uuid.UUID
    investigation_id: uuid.UUID
    title: str
    severity: str
    occurred_at: datetime | None
    received_at: datetime


@dataclass(frozen=True)
class SimilarIncident:
    id: str
    title: str
    resolved_at: datetime | None
    resolution_note: str | None
    origin: str


def _ts(dt: datetime) -> str:
    return dt.isoformat(timespec="seconds")


def _one_line(text: str, limit: int) -> str:
    return truncate(" ".join(text.split()), limit)


def build(
    incident: IncidentInfo, *, evidence: list[EvidenceRow], source_refs: dict[str, str | None], analyst_output: dict[str, Any],
    stage_outputs: dict[str, dict[str, Any]], test_runs: list[dict[str, Any]], similar: list[SimilarIncident], now: datetime,
) -> tuple[ReportOutput, IncidentReport, str]:
    refs = {e.id: f"E{i}" for i, e in enumerate(evidence, start=1)}
    by_id = {e.id: e for e in evidence}
    origin = "Demo" if any(e.origin == "Demo" for e in evidence) or any(s.origin == "Demo" for s in similar) else "Live"
    hypotheses = analyst_output.get("hypotheses") or []
    # A rejected hypothesis is listed with its status but never presented as the leading explanation.
    leading = next((h for h in hypotheses if h.get("status") != "Rejected"), None)

    def cite(ids: list[str]) -> list[str]:
        return [refs[i] for i in ids if i in refs]

    # Known facts: what supports the leading hypothesis, most reliable first. Each fact is one evidence item.
    facts: list[dict[str, Any]] = []
    if leading:
        supporting = sorted((by_id[i] for i in leading["supportingEvidenceIds"] if i in by_id), key=lambda e: -e.reliability)
        facts = [{"text": _one_line(e.title, 1000), "evidenceRefs": [refs[e.id]]} for e in supporting[:MAX_FACTS]]

    unknowns: list[str] = []
    limitations: list[str] = []
    for name in ("triage", "log_investigator", "metrics_investigator", "deployment_investigator", "code_investigator", "test_runner", "analyst_critic"):
        out = stage_outputs.get(name) or {}
        unknowns += [str(m) for m in out.get("missingInformation") or []]
        limitations += [f"{name.replace('_', ' ')}: {lim}" for lim in out.get("limitations") or []]
    if leading:
        unknowns = [str(m) for m in leading.get("missingEvidence") or []] + unknowns
    unknowns = [truncate(u, 500) for u in dict.fromkeys(unknowns)][:30]
    limitations = [truncate(lim, 1000) for lim in dict.fromkeys(limitations)][:30]

    timeline: list[dict[str, Any]] = []
    start = incident.occurred_at or incident.received_at
    timeline.append({"at": start, "label": "Incident start (as reported)" if incident.occurred_at else
                     "Incident received (no start time was reported)", "evidenceRefs": []})
    for e in evidence:
        kind = e.metadata.get("kind")
        if e.type == "Commit" and e.occurred_at:
            timeline.append({"at": e.occurred_at, "label": _one_line(e.title, 500), "evidenceRefs": [refs[e.id]]})
        elif kind == "deploy_keywords" and e.occurred_at:
            timeline.append({"at": e.occurred_at, "label": "Log records mention a deployment or release", "evidenceRefs": [refs[e.id]]})
        elif kind == "deployment_run" and e.occurred_at:
            listed = e.metadata.get("matchedBy") != "default_branch"
            status = str(e.metadata.get("status") or "run")
            prefix = ("Deployed" if listed else "Pipeline succeeded") if status == "succeeded" else f"Pipeline {status}"
            timeline.append({"at": e.occurred_at, "label": _one_line(f"{prefix}: {e.title}", 500), "evidenceRefs": [refs[e.id]]})
        elif kind == "metric_query" and e.occurred_at and any(s.get("rose") for s in e.metadata.get("series") or []):
            timeline.append({"at": e.occurred_at, "label": _one_line(f"Metric rose: {e.title}", 500), "evidenceRefs": [refs[e.id]]})
        elif kind == "error_group" and e.metadata.get("firstSeen"):
            timeline.append({"at": datetime.fromisoformat(e.metadata["firstSeen"]),
                             "label": _one_line(f"First error of group: {e.title}", 500), "evidenceRefs": [refs[e.id]]})
    timeline.sort(key=lambda t: t["at"])

    report_hypotheses = [{
        "rank": h["rank"], "id": h["id"], "kind": h["kind"], "status": h["status"], "investigativeScore": h["investigativeScore"],
        "scoreRationale": h["scoreRationale"], "explanation": h["explanation"],
        "supportingRefs": cite(h["supportingEvidenceIds"]), "contradictingRefs": cite(h["contradictingEvidenceIds"]),
        "verificationPlan": h["verificationPlan"],
    } for h in hypotheses]

    if leading:
        headline = truncate(f"Leading hypothesis: {KIND_LABELS.get(leading['kind'], leading['kind']).lower()}, "
                            f"{leading['status'].lower()}, investigative score {leading['investigativeScore']:.2f}. "
                            f"{leading['explanation']}", 1000)
    else:
        headline = ("No hypothesis is supported by the available evidence." if hypotheses
                    else "No hypothesis could be formed from the available evidence.")

    content = IncidentReport.model_validate({
        "schemaVersion": 1, "incidentId": incident.id, "investigationId": incident.investigation_id, "generatedAt": now,
        "origin": origin, "headline": headline,
        "leadingHypothesis": None if not leading else {
            "id": leading["id"], "kind": leading["kind"], "status": leading["status"],
            "investigativeScore": leading["investigativeScore"], "explanation": leading["explanation"]},
        "knownFacts": facts, "unknowns": unknowns, "timeline": timeline[:40], "hypotheses": report_hypotheses,
        "evidence": [{"ref": refs[e.id], "id": e.id, "type": e.type, "title": truncate(e.title, 500),
                      "sourceRef": source_refs.get(e.id), "reliability": e.reliability, "origin": e.origin} for e in evidence][:100],
        "testRuns": [{"role": r["role"], "commit": r["commit_sha"], "runner": r["runner"], "status": r["status"],
                      "passed": r["passed"], "failed": r["failed"]} for r in test_runs][:8],
        "similarIncidents": [{"id": s.id, "title": truncate(s.title, 300), "resolvedAt": s.resolved_at,
                              "resolutionNote": None if s.resolution_note is None else truncate(s.resolution_note, 2000),
                              "origin": s.origin} for s in similar][:5],
        "nextSteps": (leading or {}).get("verificationPlan", [])[:10] if leading else
                     ["Connect logs and the repository for the affected services, then investigate again."],
        "limitations": limitations,
    })
    markdown = render_markdown(incident, content)
    output = ReportOutput.model_validate({
        "schemaVersion": 1, "agent": AGENT_NAME, "status": "completed",
        "summary": truncate(f"Report generated with {len(evidence)} evidence reference(s) and {len(hypotheses)} hypothesis(es). {headline}", 2000),
        "findings": [headline], "evidenceIds": [], "missingInformation": unknowns, "limitations": limitations[:30], "errors": [],
        "reportId": None,
    })
    return output, content, markdown


def render_markdown(incident: IncidentInfo, report: IncidentReport) -> str:
    """Plain Markdown for download. Text from logs and repositories is untrusted; it is kept on single lines."""
    data = report.model_dump(mode="json")
    lines = [f"# Incident report: {_one_line(incident.title, 300)}", ""]
    if data["origin"] == "Demo":
        lines += ["> **DEMO DATA.** This report is built from demo fixtures, not live evidence.", ""]
    lines += [f"- Severity: {incident.severity}",
              f"- Start: {_ts(incident.occurred_at) if incident.occurred_at else 'not reported'}",
              f"- Generated: {data['generatedAt']} by HauntOps from stored records. No model wrote this report.", "",
              "## Summary", "", _one_line(data["headline"], 1000), "",
              "The investigative score orders hypotheses by the reliability of supporting minus contradicting evidence. "
              "It is not a probability.", "", "## What is known", ""]
    lines += [f"- {f['text']} ({', '.join(f['evidenceRefs'])})" for f in data["knownFacts"]] or ["- Nothing is established by evidence."]
    lines += ["", "## What remains unknown", ""] + ([f"- {_one_line(u, 500)}" for u in data["unknowns"]] or ["- Nothing listed."])
    lines += ["", "## Timeline", ""]
    lines += [f"- {t['at']}: {_one_line(t['label'], 500)}" + (f" ({', '.join(t['evidenceRefs'])})" if t["evidenceRefs"] else "")
              for t in data["timeline"]]
    lines += ["", "## Hypotheses", ""]
    for h in data["hypotheses"]:
        lines += [f"{h['rank']}. **{KIND_LABELS.get(h['kind'], h['kind'])}** ({h['status']}, score {h['investigativeScore']:.2f}): "
                  f"{_one_line(h['explanation'], 2000)}",
                  f"   - Supporting: {', '.join(h['supportingRefs']) or 'none'}. Contradicting: {', '.join(h['contradictingRefs']) or 'none'}.",
                  f"   - {_one_line(h['scoreRationale'], 2000)}"]
    if not data["hypotheses"]:
        lines.append("No hypotheses.")
    if data["testRuns"]:
        lines += ["", "## Test runs", ""]
        lines += [f"- {r['role']} {r['commit'][:10]}: {r['runner']} {r['status']}"
                  + (f" ({r['passed']} passed, {r['failed']} failed)" if r["passed"] is not None else "")
                  + (" (the tests did not run)" if r["status"] == "Rejected" else "") for r in data["testRuns"]]
    lines += ["", "## Next steps", ""] + [f"- {_one_line(s, 500)}" for s in data["nextSteps"]]
    if data["similarIncidents"]:
        lines += ["", "## Similar resolved incidents (hints, not evidence)", ""]
        lines += [f"- {_one_line(s['title'], 300)}" + (f": {_one_line(s['resolutionNote'], 500)}" if s["resolutionNote"] else "")
                  for s in data["similarIncidents"]]
    lines += ["", "## Evidence", "", "| Ref | Type | Title | Source | Reliability | Origin |", "|---|---|---|---|---|---|"]
    lines += [f"| {e['ref']} | {e['type']} | {_one_line(e['title'], 200).replace('|', '/')} | "
              f"{_one_line(e['sourceRef'] or '', 200).replace('|', '/')} | {e['reliability']:.2f} | {e['origin']} |" for e in data["evidence"]]
    if data["limitations"]:
        lines += ["", "## Limitations", ""] + [f"- {_one_line(lim, 1000)}" for lim in data["limitations"]]
    return "\n".join(lines) + "\n"
