"""
Triage agent.

Deterministic facts are always computed from the incident record: the investigation time window and the
information that is missing. A model adds a summary, a severity assessment and likely affected services.
Model output is accepted only after strict validation, affected services are limited to services that exist
in the project, and when no model output is available the agent says so instead of guessing.
"""

from __future__ import annotations

import json
from dataclasses import dataclass
from datetime import datetime, timedelta
from typing import Literal

from pydantic import BaseModel, ConfigDict, Field, ValidationError

from hauntops_worker.contracts.generated.triage_output_schema import TriageOutput
from hauntops_worker.models import ModelProvider, ModelRequest, ModelResult, ModelUnavailable
from hauntops_worker.safety import UNTRUSTED_RULES, redact, truncate, wrap_untrusted

AGENT_NAME = "triage"
# Window around the reported start time. Heuristic defaults; the basis is recorded with every window.
WINDOW_BEFORE = timedelta(hours=2)
WINDOW_AFTER = timedelta(hours=1)
WINDOW_WITHOUT_START = timedelta(hours=6)


@dataclass(frozen=True)
class TriageInput:
    title: str
    description: str
    severity: str
    occurred_at: datetime | None
    received_at: datetime
    service_names: list[str]
    reported_service: str | None
    # Names the reported service had before it was renamed; logs stored under them belong to it too.
    reported_service_previous_names: tuple[str, ...] = ()


class TriageModelResponse(BaseModel):
    """The only shape accepted from the model. Unknown fields are rejected."""

    model_config = ConfigDict(extra="forbid")

    summary: str = Field(min_length=1, max_length=2000)
    severityAssessment: Literal["Low", "Medium", "High", "Critical"]
    affectedServices: list[str] = Field(max_length=20)
    missingInformation: list[str] = Field(max_length=20)
    findings: list[str] = Field(max_length=20)


SYSTEM_PROMPT = (
    "You are the triage stage of HauntOps, an incident investigation tool. "
    "Read the incident and return JSON with exactly these keys: summary (string, at most 3 sentences), "
    "severityAssessment (one of Low, Medium, High, Critical), affectedServices (array of names copied exactly "
    "from the provided service list, empty if none apply or none are listed), missingInformation (array of short "
    "strings naming facts an investigator still needs), findings (array of short observations stated in the incident). "
    "Only use information present in the input. Do not invent services, commits, log lines, metrics or causes. "
    "If something is unknown, list it under missingInformation. " + UNTRUSTED_RULES
)


def time_window(data: TriageInput) -> tuple[datetime, datetime, str]:
    if data.occurred_at is not None:
        return (
            data.occurred_at - WINDOW_BEFORE,
            data.occurred_at + WINDOW_AFTER,
            "Reported start time minus 2 hours to plus 1 hour.",
        )
    return (
        data.received_at - WINDOW_WITHOUT_START,
        data.received_at,
        "No start time was reported; using the 6 hours before the incident was received.",
    )


def deterministic_missing(data: TriageInput) -> list[str]:
    missing: list[str] = []
    if data.occurred_at is None:
        missing.append("The time the problem started was not reported.")
    if data.reported_service is None:
        missing.append("No affected service was specified on the incident.")
    if not data.service_names:
        missing.append("The project has no registered services, so service impact cannot be mapped.")
    if len(data.description.strip()) < 40:
        missing.append("The incident description is very short.")
    return missing


def build_request(data: TriageInput, max_output_tokens: int) -> ModelRequest:
    services = ", ".join(sorted(data.service_names)) if data.service_names else "(none registered)"
    started = data.occurred_at.isoformat() if data.occurred_at else "not reported"
    user = "\n".join(
        [
            f"Reported severity: {data.severity}",
            f"Reported start time: {started}",
            f"Reported service: {data.reported_service or 'not specified'}",
            f"Project services: {services}",
            "Incident title:",
            wrap_untrusted("incident.title", data.title),
            "Incident description:",
            wrap_untrusted("incident.description", data.description),
        ]
    )
    return ModelRequest(
        agent=AGENT_NAME,
        system=SYSTEM_PROMPT,
        user=user,
        output_schema=TriageModelResponse.model_json_schema(),
        max_output_tokens=max_output_tokens,
    )


def _dedupe(items: list[str], limit: int) -> list[str]:
    seen: set[str] = set()
    out: list[str] = []
    for item in items:
        key = item.strip().lower()
        if key and key not in seen:
            seen.add(key)
            out.append(item.strip())
    return out[:limit]


def run_triage(data: TriageInput, provider: ModelProvider, *, max_output_tokens: int, max_validation_retries: int) -> TriageOutput:
    start, end, basis = time_window(data)
    missing = deterministic_missing(data)
    limitations: list[str] = []
    errors: list[str] = []
    base = {
        "schemaVersion": 1,
        "agent": AGENT_NAME,
        "evidenceIds": [],
        "timeWindow": {"start": start, "end": end, "basis": basis},
    }

    request = build_request(data, max_output_tokens)
    result: ModelResult | None = None
    parsed: TriageModelResponse | None = None
    attempts = 0
    while attempts <= max_validation_retries:
        attempts += 1
        try:
            result = provider.complete(request)
        except ModelUnavailable as ex:
            limitations.append(str(ex))
            return TriageOutput.model_validate({
                **base,
                "status": "unavailable",
                "summary": "Triage could not use a model, so only facts derived from the incident record are reported.",
                "findings": [], "missingInformation": _dedupe(missing, 20), "limitations": limitations,
                "errors": [], "severityAssessment": None, "affectedServices": [], "modelCall": None,
            })
        try:
            parsed = TriageModelResponse.model_validate(json.loads(result.content))
            break
        except (json.JSONDecodeError, ValidationError) as ex:
            detail = "not valid JSON" if isinstance(ex, json.JSONDecodeError) else f"{ex.error_count()} schema violation(s)"
            errors.append(f"Model output attempt {attempts} rejected: {detail}.")
            if result.origin == "Recorded":
                break  # a recording returns the same content every time; retrying cannot help

    assert result is not None
    model_call = {"provider": result.provider, "model": result.model, "origin": result.origin, "recordingId": result.recording_id,
                  "attempts": result.attempts[:10], "inputTokens": result.input_tokens, "outputTokens": result.output_tokens,
                  "cost": result.cost, "profileName": result.profile_name}
    if parsed is None:
        limitations.append("No model output passed validation, so no model-derived triage is reported.")
        return TriageOutput.model_validate({
            **base,
            "status": "failed",
            "summary": "Triage rejected the model output because it did not match the required format.",
            "findings": [], "missingInformation": _dedupe(missing, 20), "limitations": limitations,
            "errors": errors[:20], "severityAssessment": None, "affectedServices": [], "modelCall": model_call,
        })

    known = {name.lower(): name for name in data.service_names}
    kept = [known[s.strip().lower()] for s in parsed.affectedServices if s.strip().lower() in known]
    dropped = [s for s in parsed.affectedServices if s.strip().lower() not in known]
    if dropped:
        limitations.append(
            "Ignored service names the model mentioned that are not registered in the project: "
            + truncate(", ".join(redact(s) for s in dropped[:10]), 800)
        )
    if result.origin == "Recorded":
        limitations.append("Model output was replayed from a recorded run, not produced by a live model call.")

    return TriageOutput.model_validate({
        **base,
        "status": "completed",
        "summary": truncate(redact(parsed.summary), 2000),
        "findings": [truncate(redact(f), 1000) for f in _dedupe(parsed.findings, 20)],
        "missingInformation": [truncate(redact(m), 500) for m in _dedupe(missing + parsed.missingInformation, 20)],
        "limitations": limitations[:20],
        "errors": errors[:20],
        "severityAssessment": parsed.severityAssessment,
        "affectedServices": _dedupe(kept, 20),
        "modelCall": model_call,
    })
