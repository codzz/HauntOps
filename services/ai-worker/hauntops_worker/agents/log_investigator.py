"""
Log investigator.

Deterministic analysis of the project's ingested structured logs inside the triage time window. No model is
called, so nothing here can be invented: every finding is computed from stored records and every group is
backed by an evidence row that lists the original record ids.

- Groups error and fatal records by service and normalised message.
- Compares the error rate per 5-minute bucket with the earlier part of the window.
- Follows request ids across services for the largest groups.
- Flags records that mention a deployment or release (keyword match, reported as such).
"""

from __future__ import annotations

import re
from collections import defaultdict
from dataclasses import dataclass
from datetime import datetime, timedelta
from typing import Any

from hauntops_worker.contracts.generated.log_investigator_output_schema import LogInvestigatorOutput
from hauntops_worker.db import Origin
from hauntops_worker.evidence import EvidenceDraft
from hauntops_worker.outside_cause import find_outside_failure
from hauntops_worker.safety import redact, truncate

AGENT_NAME = "log_investigator"
MAX_RECORDS = 20_000
MAX_GROUPS = 10
MAX_CHAINS = 3
MAX_EXCERPT_LINES = 5
MAX_RECORD_IDS = 20
BUCKET = timedelta(minutes=5)
MIN_WARNINGS = 3  # a recognised warning seen less often is not evidence
SPIKE_MIN_COUNT = 3
SPIKE_FACTOR = 5.0
ERROR_LEVELS = {"error", "fatal"}
WARNING_LEVELS = {"warn", "warning"}

RELIABILITY_GROUP = 0.9
RELIABILITY_CHAIN = 0.8
RELIABILITY_WARNING = 0.7
RELIABILITY_KEYWORD = 0.5
NOTES_STRUCTURED = "Structured log records ingested through the HauntOps log API. Timestamps are as reported by the emitting service."
NOTES_PULLED = "Read from {sources} at investigation time. Timestamps are as stored by that system."
NOTES_CHAIN = "Correlated by request id. Correct only if services pass the id along unchanged."
NOTES_KEYWORD = "Keyword match on deploy, release, rollout or upgrade. Not a confirmed deployment record."
DEMO_NOTE = " Demo fixture data, not live evidence."

_UUID = re.compile(r"\b[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}\b")
_HEX = re.compile(r"\b[0-9a-fA-F]{8,}\b")
_QUOTED = re.compile(r"\"[^\"]*\"|'[^']*'")
# Numbers not glued to a preceding letter: matches "5000ms" and "500", keeps "v2" and "sha256".
_NUMBER = re.compile(r"(?<![A-Za-z_])\d+(?:\.\d+)?")
_SPACE = re.compile(r"\s+")
_DEPLOY = re.compile(r"(?i)\b(deploy(?:ed|ment|ing)?|releas(?:e|ed|ing)|roll(?:out|ed out)|upgrad(?:e|ed|ing))\b")


@dataclass(frozen=True)
class LogRow:
    id: str
    logged_at: datetime
    level: str
    service: str
    message: str
    request_id: str | None
    source: str
    source_record_id: str | None
    origin: Origin
    pulled: bool = False  # read from a connected log source (Loki, Elastic, Azure Monitor) during an investigation


PATTERN_LIMIT = 300


def normalise(text: str) -> str:
    """Replace ids, quoted values, hex and numbers with placeholders and collapse whitespace. No redaction, no cut."""
    s = _UUID.sub("<uuid>", text)
    s = _QUOTED.sub("<str>", s)
    s = _HEX.sub("<hex>", s)
    s = _NUMBER.sub("<n>", s)
    return _SPACE.sub(" ", s).strip()


def fingerprint(message: str) -> str:
    """
    The message pattern shared by the log investigator and the log detector: records that differ only in ids,
    numbers or quoted values get the same pattern. The full raw message is redacted first, then normalised, then cut
    to 300 characters, so a secret that straddles the cut is never kept in part. The result is already redacted:
    never redact it again (a marker cut by the limit would be expanded back past it).
    """
    return truncate(normalise(redact(message)), PATTERN_LIMIT)


def _records(n: int) -> str:
    return f"{n} record" if n == 1 else f"{n} records"


def _label(group: dict[str, Any]) -> str:
    return f'{group["service"]} "{truncate(group["sampleMessage"], 80)}" ({_records(group["count"])})'


def _ts(dt: datetime) -> str:
    return dt.isoformat(timespec="seconds")


def _line(r: LogRow) -> str:
    rid = f" [{r.request_id}]" if r.request_id else ""
    return truncate(redact(f"{_ts(r.logged_at)} {r.level.upper()} {r.service}{rid} {r.message}"), 500)


def _excerpt(rows: list[LogRow]) -> str:
    if len(rows) <= MAX_EXCERPT_LINES:
        chosen = rows
    else:  # first records, then the most recent one
        chosen = rows[: MAX_EXCERPT_LINES - 1] + [rows[-1]]
    lines = [_line(r) for r in chosen]
    if len(rows) > len(chosen):
        lines.insert(len(chosen) - 1, f"... {len(rows) - len(chosen)} more records ...")
    return "\n".join(lines)


def _origin(rows: list[LogRow]) -> Origin:
    # Never present demo data as live: one demo record makes the whole piece of evidence demo.
    return "Demo" if any(r.origin == "Demo" for r in rows) else "Live"


def _notes(base: str, origin: Origin) -> str:
    return base + (DEMO_NOTE if origin == "Demo" else "")


def _group_notes(rows: list[LogRow], origin: Origin) -> str:
    pulled = sorted({r.source for r in rows if r.pulled})
    if not pulled:
        return _notes(NOTES_STRUCTURED, origin)
    text = NOTES_PULLED.format(sources=", ".join(pulled))
    if any(not r.pulled for r in rows):
        text += " Some records were ingested through the HauntOps log API."
    return _notes(text, origin)


def _warning_groups(rows: list[LogRow]) -> list[EvidenceDraft]:
    """Repeated warnings that report a failure of another system, largest first. Other warnings are left out."""
    grouped: dict[tuple[str, str], list[LogRow]] = defaultdict(list)
    failures: dict[tuple[str, str], dict[str, str]] = {}
    for r in rows:
        failure = find_outside_failure(r.message) if r.level.lower() in WARNING_LEVELS else None
        if failure:
            key = (r.service, fingerprint(r.message))
            grouped[key].append(r)
            failures.setdefault(key, failure)
    ranked = sorted(((k, m) for k, m in grouped.items() if len(m) >= MIN_WARNINGS), key=lambda kv: (-len(kv[1]), kv[1][0].logged_at))
    drafts = []
    for (service, pattern), members in ranked[:MAX_GROUPS]:
        origin = _origin(members)
        drafts.append(EvidenceDraft(
            type="Log", provider=AGENT_NAME,
            title=truncate(f"{_records(len(members))} from {service}: \"{truncate(pattern, 120)}\"", 300),
            summary=(f"{_records(len(members))} at level {members[0].level.lower()} from {service} between {_ts(members[0].logged_at)} "
                     f"and {_ts(members[-1].logged_at)}. Message pattern: {pattern}"),
            reliability=RELIABILITY_WARNING, reliability_notes=_group_notes(members, origin), origin=origin,
            source_ref=f"log_records/{members[0].id}", occurred_at=members[0].logged_at, excerpt=_excerpt(members),
            metadata={**_record_metadata(members), "kind": "warning_group", "service": service, "pattern": pattern,
                      "firstSeen": _ts(members[0].logged_at), "lastSeen": _ts(members[-1].logged_at),
                      "outsideFailure": failures[(service, pattern)]},
        ))
    return drafts


def _record_metadata(rows: list[LogRow]) -> dict[str, Any]:
    return {
        "recordIds": [r.id for r in rows[:MAX_RECORD_IDS]],
        "sourceRecordIds": [r.source_record_id for r in rows[:MAX_RECORD_IDS] if r.source_record_id],
        "sources": sorted({r.source for r in rows}),
        "recordCount": len(rows),
    }


def _unavailable(window_start: datetime, window_end: datetime, project_id: str, pull_notes: list[str]) -> LogInvestigatorOutput:
    return LogInvestigatorOutput.model_validate({
        "schemaVersion": 1, "agent": AGENT_NAME, "status": "unavailable",
        "summary": "No logs have been ingested for this project, so there is no log evidence.",
        "findings": [], "evidenceIds": [], "errors": [],
        "missingInformation": ["Application logs for the affected services."],
        "limitations": [f"No log records exist for this project. Send structured logs to POST /api/v1/projects/{project_id}/logs "
                        "(see docs/log-ingestion.md), or connect Grafana Loki, Elastic or Azure Monitor on the Integrations page.",
                        *pull_notes][:20],
        "timeWindow": {"start": window_start, "end": window_end},
        "recordsScanned": 0, "scanTruncated": False, "errorGroups": [],
    })


def investigate(
    rows: list[LogRow], *, window_start: datetime, window_end: datetime, project_id: str, project_has_logs: bool, truncated: bool,
    pull_notes: list[str] | None = None, sources_read: list[str] | None = None,
) -> tuple[LogInvestigatorOutput, list[EvidenceDraft]]:
    """
    project_has_logs: the project has pushed (ingested) logs. sources_read: connected log sources that answered for this
    window; pull_notes: limitations from reading them. With neither pushed logs nor a source that answered, there is no
    log evidence and the stage is unavailable.
    """
    pull_notes = list(pull_notes or [])
    sources_read = list(sources_read or [])
    if not project_has_logs and not sources_read:
        return _unavailable(window_start, window_end, project_id, pull_notes), []

    findings: list[str] = []
    limitations: list[str] = list(pull_notes)
    missing: list[str] = []
    evidence: list[EvidenceDraft] = []
    if truncated:
        limitations.append(f"The window held more than {MAX_RECORDS} records. The {MAX_RECORDS} most relevant were scanned: the "
                           "reported service first, then warnings and errors, then those closest to the start time.")

    base = {"schemaVersion": 1, "agent": AGENT_NAME, "status": "completed", "errors": [],
            "timeWindow": {"start": window_start, "end": window_end}, "recordsScanned": len(rows), "scanTruncated": truncated}

    if not rows:
        if sources_read:
            limitations.append(f"{', '.join(sources_read)} returned no records for the investigated services in the window.")
        if project_has_logs:
            limitations.append("Logs exist for this project, but none fall inside the investigation window. "
                               "Check the incident start time.")
        return LogInvestigatorOutput.model_validate({
            **base, "summary": f"No log records were found between {_ts(window_start)} and {_ts(window_end)}.",
            "findings": [], "evidenceIds": [], "missingInformation": ["Log records from the incident time window."],
            "limitations": limitations, "errorGroups": [],
        }), []

    services = sorted({r.service for r in rows})
    errors = [r for r in rows if r.level.lower() in ERROR_LEVELS]
    limitations.append("Only error and fatal records are grouped. Warnings and slow requests are not analysed as errors.")
    if not errors:
        warnings = _warning_groups(rows)
        evidence.extend(warnings)
        findings.extend(truncate(f"There are no error records. {w.title}", 1000) for w in warnings)

    # 1. Recurring error groups.
    grouped: dict[tuple[str, str], list[LogRow]] = defaultdict(list)
    for r in errors:
        grouped[(r.service, fingerprint(r.message))].append(r)
    ranked = sorted(grouped.items(), key=lambda kv: (-len(kv[1]), kv[1][0].logged_at))
    if len(ranked) > MAX_GROUPS:
        limitations.append(f"{len(ranked)} error patterns were found; only the {MAX_GROUPS} largest have evidence.")
    error_groups: list[dict[str, Any]] = []
    for (service, fp), members in ranked[:MAX_GROUPS]:
        origin = _origin(members)
        sample = truncate(redact(members[0].message), 500)
        # Read from the full message: the pattern hides numbers, such as the 503 another system answered with.
        failure = find_outside_failure(members[0].message)
        draft = EvidenceDraft(
            type="Log", provider=AGENT_NAME,
            title=truncate(f"{_records(len(members))} from {service}: \"{truncate(fp, 120)}\"", 300),
            summary=(f"{_records(len(members))} at level {members[0].level.lower()} from {service} between {_ts(members[0].logged_at)} "
                     f"and {_ts(members[-1].logged_at)}. Message pattern: {fp}"),
            reliability=RELIABILITY_GROUP, reliability_notes=_group_notes(members, origin), origin=origin,
            source_ref=f"log_records/{members[0].id}", occurred_at=members[0].logged_at, excerpt=_excerpt(members),
            metadata={**_record_metadata(members), "kind": "error_group", "service": service, "pattern": fp,
                      "firstSeen": _ts(members[0].logged_at), "lastSeen": _ts(members[-1].logged_at),
                      "requestIds": sorted({m.request_id for m in members if m.request_id})[:10],
                      **({"outsideFailure": failure} if failure else {})},
        )
        evidence.append(draft)
        error_groups.append({"service": service, "count": len(members), "firstSeen": members[0].logged_at,
                             "lastSeen": members[-1].logged_at, "sampleMessage": sample, "evidenceId": draft.id})
        findings.append(truncate(f"{service}: {_records(len(members))} like \"{sample}\" from {_ts(members[0].logged_at)} "
                                 f"to {_ts(members[-1].logged_at)}.", 1000))

    # 2. Error rate change.
    spike_at: datetime | None = None
    if errors:
        buckets: dict[int, int] = defaultdict(int)
        for r in errors:
            buckets[int((r.logged_at - window_start) / BUCKET)] += 1
        last_bucket = int((window_end - window_start) / BUCKET)
        counts = [buckets.get(i, 0) for i in range(last_bucket + 1)]
        for i, n in enumerate(counts):
            if n < SPIKE_MIN_COUNT:
                continue
            if i == 0:
                limitations.append("Error records are present from the start of the window, so there is no earlier baseline to compare against.")
                break
            baseline = sum(counts[:i]) / i
            if n >= SPIKE_FACTOR * max(baseline, 0.2):
                spike_at = window_start + i * BUCKET
                findings.append(f"Error records rose from an average of {baseline:.1f} to {n} per 5 minutes in the interval starting {_ts(spike_at)}.")
                new = [g for g in error_groups if spike_at <= g["firstSeen"] < spike_at + BUCKET]
                before = [g for g in error_groups if g["firstSeen"] < spike_at]
                if new:
                    findings.append("Error patterns that first appear in that interval: "
                                    + "; ".join(_label(g) for g in new) + ".")
                if before:
                    findings.append("Error patterns already present before the rate change: "
                                    + "; ".join(_label(g) for g in before) + ".")
                break
        if spike_at is None and not any("no earlier baseline" in item for item in limitations):
            findings.append("No sharp change in the error rate was found inside the window.")

    # 3. Request chains across services, for the largest groups.
    chained: set[str] = set()
    by_request: dict[str, list[LogRow]] = defaultdict(list)
    for r in rows:
        if r.request_id:
            by_request[r.request_id].append(r)
    for (_, _), members in ranked[:MAX_GROUPS]:
        if len(chained) >= MAX_CHAINS:
            break
        rid = next((m.request_id for m in members if m.request_id), None)
        if rid is None or rid in chained:
            continue
        chain = by_request[rid]
        if len({c.service for c in chain}) < 2:
            continue
        chained.add(rid)
        origin = _origin(chain)
        path = " -> ".join(f"{c.service} {c.level.lower()}" for c in chain[:8])
        evidence.append(EvidenceDraft(
            type="Log", provider=AGENT_NAME,
            title=truncate(f"Request {rid} across {len({c.service for c in chain})} services", 300),
            summary=truncate(f"Records sharing request id {rid}, in order: {path}.", 1000),
            reliability=RELIABILITY_CHAIN, reliability_notes=_notes(NOTES_CHAIN, origin), origin=origin,
            source_ref=f"log_records/{chain[0].id}", occurred_at=chain[0].logged_at, excerpt=_excerpt(chain),
            metadata={**_record_metadata(chain), "kind": "request_chain", "requestId": rid},
        ))
        findings.append(truncate(f"Request {rid} passes through {path}.", 1000))
    if errors and not any(r.request_id for r in errors):
        missing.append("Error records carry no request id, so they cannot be followed across services.")

    # 4. Records that mention a deployment or release (correlation only).
    markers = [r for r in rows if r.level.lower() not in ERROR_LEVELS and _DEPLOY.search(r.message)][:MAX_EXCERPT_LINES]
    if markers:
        origin = _origin(markers)
        evidence.append(EvidenceDraft(
            type="Log", provider=AGENT_NAME,
            title=f"Records mentioning a deployment or release ({len(markers)})",
            summary=f"{len(markers)} records match deployment keywords. The first is from {markers[0].service} at {_ts(markers[0].logged_at)}.",
            reliability=RELIABILITY_KEYWORD, reliability_notes=_notes(NOTES_KEYWORD, origin), origin=origin,
            source_ref=f"log_records/{markers[0].id}", occurred_at=markers[0].logged_at, excerpt=_excerpt(markers),
            metadata={**_record_metadata(markers), "kind": "deploy_keywords"},
        ))
        if spike_at is not None:
            lead = [m for m in markers if timedelta(0) <= spike_at - m.logged_at <= timedelta(hours=1)]
            if lead:
                minutes = int((spike_at - lead[0].logged_at).total_seconds() // 60)
                findings.append(f"A record mentioning a deployment or release ({lead[0].service}) appears {minutes} minutes "
                                "before the error rate change. This is a time correlation, not proof of cause.")
    else:
        missing.append("No log record mentions a deployment or release in the window; the deployment investigator reads CI/CD records.")

    # Display order: largest error groups first, then request chains, then keyword matches.
    for rank, item in enumerate(evidence):
        item.metadata["rank"] = rank

    summary = (f"Scanned {len(rows)} log records from {len(services)} services between {_ts(window_start)} and {_ts(window_end)}. "
               f"Found {len(errors)} error records in {len(grouped)} patterns.")
    output = LogInvestigatorOutput.model_validate({
        **base, "summary": summary, "findings": findings[:20], "evidenceIds": [e.id for e in evidence],
        "missingInformation": missing[:20], "limitations": limitations[:20], "errorGroups": error_groups,
    })
    return output, evidence
