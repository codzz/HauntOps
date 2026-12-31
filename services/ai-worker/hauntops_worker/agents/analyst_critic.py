"""
Root-cause analyst and critic.

Rule-based, no model call. The analyst builds competing hypotheses only from evidence already stored for this
investigation; the critic then challenges each one. Nothing here can introduce a fact: every hypothesis cites
evidence ids, and anything not backed by evidence is listed as missing.

Investigative score = sum of the reliabilities of supporting evidence - sum of the reliabilities of contradicting
evidence. It is a heuristic for ordering hypotheses, not a probability, and the rationale shows the arithmetic.

One bounded targeted step: for the leading code-change hypothesis, look for records with the same error pattern
in the 24 hours before the commit. Their presence contradicts the hypothesis; their absence (with log coverage)
supports it. Absence without log coverage is reported as missing evidence, not as support.
"""

from __future__ import annotations

import uuid
from collections.abc import Callable
from dataclasses import dataclass, field
from datetime import datetime, timedelta
from typing import Any

from hauntops_worker.contracts.generated.analyst_critic_output_schema import AnalystCriticOutput
from hauntops_worker.db import Origin
from hauntops_worker.evidence import EvidenceDraft
from hauntops_worker.safety import truncate

AGENT_NAME = "analyst_critic"
MAX_OTHER_COMMITS = 3
MAX_NAMED = 5  # commits or symbols named in one sentence
LOOKBACK_BEFORE_COMMIT = timedelta(hours=24)
BACKGROUND_LEAD = timedelta(minutes=30)  # errors logged this long before the incident start were there all along
RECENT_DEPLOYMENT = timedelta(hours=2)
DEPLOYMENT_LOOKBACK = timedelta(hours=24)
RELIABILITY_ABSENCE = 0.6
RELIABILITY_PRESENCE = 0.85
SUPPORTED_MIN_SCORE = 2.0
SCORING = ("Investigative score = sum of the reliability values of supporting evidence minus the sum for contradicting "
           "evidence. It orders hypotheses by how much stored evidence backs them; it is not a probability.")
DEMO_NOTE = " Demo fixture data, not live evidence."


@dataclass(frozen=True)
class EvidenceRow:
    id: str
    type: str
    provider: str
    title: str
    reliability: float
    origin: str
    occurred_at: datetime | None
    metadata: dict[str, Any]


@dataclass(frozen=True)
class PriorErrors:
    """Result of the targeted query: records in the look-back window, and those matching the error pattern."""

    records_in_window: int
    matching: list[dict[str, Any]]


ErrorsBefore = Callable[[str, str, datetime, datetime], PriorErrors]


@dataclass
class Draft:
    kind: str
    explanation: str
    supporting: list[EvidenceRow] = field(default_factory=list)
    contradicting: list[EvidenceRow] = field(default_factory=list)
    services: list[str] = field(default_factory=list)
    plan: list[str] = field(default_factory=list)
    critique: list[str] = field(default_factory=list)
    missing: list[str] = field(default_factory=list)
    commit: str | None = None
    status: str = "Proposed"
    id: uuid.UUID = field(default_factory=uuid.uuid4)

    @property
    def score(self) -> float:
        return round(sum(e.reliability for e in self.supporting) - sum(e.reliability for e in self.contradicting), 3)

    def rationale(self) -> str:
        plus = " + ".join(f"{e.reliability:.2f} ({e.type})" for e in self.supporting) or "0"
        minus = " + ".join(f"{e.reliability:.2f} ({e.type})" for e in self.contradicting) or "0"
        return truncate(f"Supporting: {plus}. Contradicting: {minus}. Score = {self.score:.2f}.", 2000)


def _parse_time(value: object) -> datetime | None:
    if not isinstance(value, str):
        return None
    try:
        return datetime.fromisoformat(value.replace("Z", "+00:00"))
    except ValueError:
        return None


def _ts(dt: datetime) -> str:
    return dt.isoformat(timespec="seconds")


def _started_long_before(group: EvidenceRow, incident_at: datetime | None) -> bool:
    first = _parse_time(group.metadata.get("firstSeen"))
    return first is not None and incident_at is not None and first < incident_at - BACKGROUND_LEAD


def _named_outside_failure(error_groups: list[EvidenceRow], incident_at: datetime | None) -> EvidenceRow | None:
    """The largest error group that reports a failure of another system, unless it is background noise: fewer than half
    as many records as the largest error group. Groups that began with the incident are compared with each other first,
    so errors that were logged all along do not hide a new failure."""
    def count(e: EvidenceRow) -> int:
        return int(e.metadata.get("recordCount") or 0)

    recent = [g for g in error_groups if not _started_long_before(g, incident_at)]
    for candidates in (recent, error_groups):
        named = max((g for g in candidates if g.metadata.get("outsideFailure")), key=count, default=None)
        if named is not None and count(named) * 2 >= max(count(g) for g in candidates):
            return named
    return None


KIND_ORDER = ("code_change", "deployment", "other_change", "outside_repository")


def _rank_key(d: Draft) -> tuple[float, int, float, str]:
    """Higher score first, then kind. Equal scores of one kind go to the most recent commit, the change closest to the
    incident, then to the lower commit id, so the order never depends on the order the evidence arrived in."""
    committed = max((e.occurred_at for e in d.supporting if e.type == "Commit" and e.occurred_at), default=None)
    return (-d.score, KIND_ORDER.index(d.kind), -committed.timestamp() if committed else 0.0, d.commit or "")


def _dedupe(rows: list[EvidenceRow]) -> list[EvidenceRow]:
    seen: set[str] = set()
    return [r for r in rows if not (r.id in seen or seen.add(r.id))]  # type: ignore[func-returns-value]


def _sha(commit: EvidenceRow) -> str:
    return str(commit.metadata.get("commit"))[:10]


def _name_some(names: list[str]) -> str:
    more = len(names) - MAX_NAMED
    return ", ".join(names[:MAX_NAMED]) + (f" and {more} more" if more > 0 else "")


def _no_effect_note(idle: list[EvidenceRow], any_left: bool) -> str:
    return (f"Left out {len(idle)} commit(s) that changed only comments, layout or the names of local variables, "
            "which cannot have caused the incident: "
            f"{_name_some(sorted(_sha(c) for c in idle))}."
            + ("" if any_left else " No other commit was found, so no hypothesis about a commit was formed."))


def _choice_key(commit: EvidenceRow) -> tuple[bool, float, str]:
    """Commits that changed something the failing code calls first, then the most recent, then the lower commit id."""
    at = commit.occurred_at
    return (not commit.metadata.get("calledBySuspects"), -at.timestamp() if at else 0.0, str(commit.metadata.get("commit")))


def _other_change(c: EvidenceRow, mappings: list[EvidenceRow]) -> Draft:
    """A commit that changed none of the code in the stack frames. The frames contradict it, unless the failing code calls
    what it changed: then they say nothing either way, and it still has only its timing for support."""
    called = [str(name) for name in c.metadata.get("calledBySuspects") or []]
    opening = f"Commit {_sha(c)} (\"{c.title.split(': ', 1)[-1][:120]}\")"
    if called:
        return Draft(kind="other_change", commit=c.metadata.get("commit"), supporting=[c],
                     explanation=truncate(f"{opening} changed {_name_some(called)}, which the failing code calls. It landed in the "
                                          "window before the incident and may have caused it.", 2000),
                     plan=[truncate(f"Check whether the failing requests depend on what {_sha(c)} changed in {_name_some(called)}.", 500)])
    d = Draft(kind="other_change", commit=c.metadata.get("commit"), supporting=[c], contradicting=list(mappings),
              explanation=truncate(f"{opening} landed in the window before the incident and may have caused it.", 2000),
              plan=[f"Check whether code changed by {_sha(c)} runs in the failing requests."])
    if mappings:
        d.critique.append("Stack frames from the failing requests point into other code than this commit changed.")
    return d


def _weigh_both_fail(d: Draft, run: EvidenceRow, touched: set[str], groups: list[EvidenceRow]) -> None:
    """Tests that fail at the commit and at its parent. Only the incident's own error, raised at the parent in the code this
    commit changed, counts: it was there before. Any other failure leaves the score as it is."""
    ids = {g.id for g in groups}
    if any(e.get("logEvidenceId") in ids and e.get("symbol") in touched for e in run.metadata.get("incidentAtParent") or []):
        d.contradicting.append(run)
        d.critique.append("The incident's error already occurs in the tests at the parent commit, so the failure predates this change.")
        return
    d.critique.append("Tests already failed at the parent commit, so they show nothing about this change.")
    if run.metadata.get("newlyFailing"):
        d.critique.append("Some tests are reported as failed only at this commit. One run cannot show that they passed before or "
                          "exclude a flaky test, so they are not counted.")


def analyse(
    evidence: list[EvidenceRow], *, code_output: dict[str, Any], tests_output: dict[str, Any], errors_before: ErrorsBefore | None,
    incident_at: datetime | None = None, deployments_output: dict[str, Any] | None = None,
) -> tuple[AnalystCriticOutput, list[EvidenceDraft], list[Draft]]:
    base = {"schemaVersion": 1, "agent": AGENT_NAME, "errors": [], "scoring": SCORING, "targetedSteps": []}
    if not evidence:
        return AnalystCriticOutput.model_validate({
            **base, "status": "unavailable", "summary": "No evidence was collected, so no hypothesis can be formed.",
            "findings": [], "evidenceIds": [], "hypotheses": [],
            "missingInformation": ["Logs, repository access or test results for the affected services."],
            "limitations": ["Every earlier stage reported that its data source was unavailable."],
        }), [], []

    by_id = {e.id: e for e in evidence}
    logs = [e for e in evidence if e.type == "Log" and e.provider == "log_investigator"]
    error_groups = [e for e in logs if e.metadata.get("kind") == "error_group"]
    deploy_markers = [e for e in logs if e.metadata.get("kind") == "deploy_keywords"]
    mappings = [e for e in evidence if e.type == "Analyzer"]
    commits = [e for e in evidence if e.type == "Commit"]
    # A commit that changes only comments, layout or the names of local variables cannot have caused the incident, so it takes no place.
    idle = [c for c in commits if c.metadata.get("noCodeEffect")]
    candidates = [c for c in commits if not c.metadata.get("noCodeEffect")]
    reproductions = [e for e in evidence if e.type == "Reproduction"]
    deployments = [e for e in evidence if e.type == "Deployment" and e.metadata.get("kind") == "deployment_run"]
    succeeded = [e for e in deployments if e.metadata.get("status") == "succeeded" and e.occurred_at is not None]
    ci_cd_read = (deployments_output or {}).get("status") == "completed"
    # The absence of a deployment is only a conclusion when every connected source was read in full.
    ci_cd_complete = ci_cd_read and (deployments_output or {}).get("complete") is True
    read_anchor = _parse_time((deployments_output or {}).get("anchor")) or incident_at
    limitations: list[str] = []
    missing: list[str] = []
    findings: list[str] = []
    if any(e.origin == "Demo" for e in evidence):
        limitations.append("Some or all evidence is DEMO DATA from the demo fixtures, not live evidence.")
    if idle:
        limitations.append(_no_effect_note(idle, any_left=bool(candidates)))

    def mapping_symbol(m: EvidenceRow) -> str | None:
        symbol = (m.metadata.get("frameMatch") or {}).get("symbol") or {}
        return symbol.get("qualifiedName")

    def logs_for(m: EvidenceRow) -> list[EvidenceRow]:
        return [by_id[i] for i in m.metadata.get("logEvidenceIds", []) if i in by_id]

    drafts: list[Draft] = []
    stage_evidence: list[EvidenceDraft] = []
    cited_logs = {log.id for m in mappings for log in logs_for(m)}

    # Analyst 1: commits that changed code named by the stack frames.
    d: Draft | None
    for c in candidates:
        touched = set(c.metadata.get("touchesSuspects") or [])
        if not touched:
            continue
        maps = [m for m in mappings if mapping_symbol(m) in touched]
        groups = _dedupe([log for m in maps for log in logs_for(m)])
        d = Draft(kind="code_change", commit=c.metadata.get("commit"),
                  explanation=truncate(f"Commit {str(c.metadata.get('commit'))[:10]} changed {', '.join(sorted(touched))}, "
                                       "which the failing requests' stack frames pass through. The change may have introduced the error.", 2000),
                  supporting=_dedupe([c, *maps, *groups]),
                  services=sorted({str(g.metadata.get("service")) for g in groups if g.metadata.get("service")}))
        committed_at = c.occurred_at
        for g in groups:
            first = g.metadata.get("firstSeen")
            if committed_at and first and datetime.fromisoformat(first) < committed_at:
                d.contradicting.append(g)
                d.critique.append(f"The error pattern in \"{g.title[:80]}\" was already logged before this commit.")
        for r in reproductions:
            if r.metadata.get("suspectCommit") != d.commit:
                continue
            outcome = r.metadata.get("outcome")
            if outcome == "reproduced":
                d.supporting.append(r)
            elif outcome == "both_fail":
                _weigh_both_fail(d, r, touched, groups)
            elif outcome == "both_pass":
                d.critique.append("The repository's tests pass before and after this commit; they do not exercise the failure.")
        # A recorded deployment of exactly this commit, before the incident, shows the change reached production. One run is
        # enough: the same commit built by several pipelines is still one fact. Runs of listed deployment pipelines come first.
        shipped = [r for r in succeeded if d.commit and r.metadata.get("commit") == d.commit
                   and (incident_at is None or r.occurred_at <= incident_at)]  # type: ignore[operator]
        if shipped:
            d.supporting.append(max(shipped, key=lambda r: (r.metadata.get("matchedBy") != "default_branch", r.occurred_at)))
        d.plan = [f"Review the diff of {str(d.commit)[:10]} for {', '.join(sorted(touched))}.",
                  "Revert or patch the change in a staging environment and confirm the error stops.",
                  "Add a test that reproduces the failing input if none exists."]
        drafts.append(d)

    # Analyst 2: other commits in the window (time correlation only).
    others = sorted((c for c in candidates if not c.metadata.get("touchesSuspects")), key=_choice_key)
    drafts += [_other_change(c, mappings) for c in others[:MAX_OTHER_COMMITS]]

    # Analyst 3: the release itself (configuration, dependencies, infrastructure). Deployment records from CI/CD come first;
    # a keyword match in log messages is the weaker fallback.
    group_services = sorted({str(g.metadata.get("service")) for g in error_groups[:1] if g.metadata.get("service")})
    recent = max((e for e in succeeded if incident_at and incident_at - RECENT_DEPLOYMENT <= e.occurred_at <= incident_at),  # type: ignore[operator]
                 key=lambda e: e.occurred_at, default=None)  # type: ignore[arg-type, return-value]
    d = None
    if recent is not None and incident_at is not None:
        minutes = int((incident_at - recent.occurred_at).total_seconds() // 60)  # type: ignore[operator]
        d = Draft(kind="deployment", supporting=[recent, *error_groups[:1]], services=group_services,
                  explanation=truncate(f"{recent.title} ended {minutes} minutes before the incident started. That release may have changed "
                                       "configuration, dependency versions or infrastructure besides application code.", 2000),
                  plan=["Compare configuration and dependency versions between that release and the one before it.",
                        "Redeploy the previous release in a staging environment and check whether the error stops."])
        if recent.metadata.get("matchedBy") == "default_branch":
            d.critique.append("The run is not confirmed to be a deployment: no deployment pipelines are listed, so any successful run "
                              "on the default branch counts. List the deployment pipelines on the Integrations page.")
    elif deploy_markers:
        d = Draft(kind="deployment", supporting=[*deploy_markers, *error_groups[:1]], services=group_services,
                  explanation="A deployment or release shortly before the errors changed something besides application code "
                              "(configuration, dependency versions or infrastructure).",
                  plan=["Compare configuration and dependency versions between the previous and the current release.",
                        "Connect deployment records (CI/CD) so release contents can be checked."])
        d.critique.append("Based on a keyword match in log messages, not on deployment records.")
        day_before = read_anchor is not None and any(read_anchor - DEPLOYMENT_LOOKBACK <= e.occurred_at <= read_anchor for e in succeeded)  # type: ignore[operator]
        if ci_cd_complete and read_anchor is not None and not day_before:
            absence = EvidenceDraft(
                type="Deployment", provider=AGENT_NAME, title="No successful deployment in the 24 hours before the incident start",
                summary=f"The connected CI/CD sources record no successful run between {_ts(read_anchor - DEPLOYMENT_LOOKBACK)} and {_ts(read_anchor)}.",
                reliability=RELIABILITY_ABSENCE, origin="Live", occurred_at=read_anchor,
                reliability_notes="Absence in the connected CI/CD sources. A deployment made another way would not appear.",
                metadata={"kind": "no_deployment", "rank": 0})
            stage_evidence.append(absence)
            d.contradicting.append(EvidenceRow(str(absence.id), "Deployment", AGENT_NAME, absence.title, absence.reliability, "Live",
                                               read_anchor, absence.metadata))
            d.critique.append("The connected CI/CD sources show no successful deployment in the 24 hours before the start.")
        elif ci_cd_read:
            d.missing.append("Deployment records: not all connected CI/CD sources could be read in full, so a missing deployment proves nothing.")
        else:
            d.missing.append("Deployment records listing what the release contained.")
    if d is not None:
        if reproductions and any(r.metadata.get("outcome") == "reproduced" for r in reproductions):
            d.contradicting += [r for r in reproductions if r.metadata.get("outcome") == "reproduced"]
            d.critique.append("A code change alone reproduces the failure in tests, so no other release change is needed to explain it.")
        drafts.append(d)

    # Analyst 4: the failure starts outside this repository. Errors no stack frame maps into the code support it only when
    # the code was read: an unreadable repository maps nothing, which says nothing about where the errors start.
    code_read = code_output.get("status") != "unavailable"
    uncited = [g for g in error_groups if g.id not in cited_logs] if code_read else []
    # A group that reports a failure of another system names the cause and is cited, even when its frames pass through the
    # repository's code: that code made the call that failed. The frame mappings still count against the hypothesis.
    # Without any error record, a repeated warning that began with the incident can name the cause.
    warnings = [] if error_groups else [e for e in logs if e.metadata.get("kind") == "warning_group"
                                        and not _started_long_before(e, incident_at)]
    named = _named_outside_failure(error_groups or warnings, incident_at) if code_read else None
    if error_groups or named:
        supporting = _dedupe([*([named] if named else []), *uncited[:3]])
        explanation = "The errors originate outside this repository: in a dependency, the runtime, the database or another service."
        if named:
            failure = named.metadata["outsideFailure"]
            opening = ("The errors originate outside this repository" if error_groups
                       else "No errors were logged, but a repeated warning points outside this repository")
            explanation = f"{opening}: {failure['what']}. The log says: \"{failure['quote']}\"."
        d = Draft(kind="outside_repository", supporting=supporting, contradicting=list(mappings),
                  explanation=truncate(explanation, 2000),
                  services=sorted({str(g.metadata.get("service")) for g in supporting if g.metadata.get("service")}),
                  plan=["Check the health and recent changes of the services and dependencies the failing requests call."])
        if mappings:
            d.critique.append("Stack frames map into this repository's own code.")
        if not code_read:
            d.critique.append("The repository could not be read, so nothing shows whether the errors start in its code or outside it.")
            d.missing.append("The repository's code, to check whether the stack frames point into it.")
        elif error_groups and not uncited:
            d.critique.append("Every error group with stack frames is explained by repository code.")
        drafts.append(d)

    # Targeted step: errors with the same pattern before the leading code-change commit.
    steps: list[dict[str, Any]] = []
    leader = max((d for d in drafts if d.kind == "code_change"), key=lambda d: d.score, default=None)
    if leader and errors_before is not None:
        commit_row = next((e for e in leader.supporting if e.type == "Commit"), None)
        group = next((e for e in leader.supporting if e.type == "Log" and e.metadata.get("kind") == "error_group"), None)
        if commit_row and commit_row.occurred_at and group:
            start, end = commit_row.occurred_at - LOOKBACK_BEFORE_COMMIT, commit_row.occurred_at
            service, pattern = str(group.metadata.get("service")), str(group.metadata.get("pattern"))
            prior = errors_before(service, pattern, start, end)
            origin: Origin = "Demo" if group.origin == "Demo" else "Live"
            reason = "Check whether the error existed before the suspect commit."
            action = f"Searched {service} error records from {_ts(start)} to {_ts(end)} for the pattern of the largest error group."
            if prior.records_in_window == 0:
                leader.missing.append(f"Logs from {service} before the commit, to check whether the error already occurred.")
                steps.append({"reason": reason, "action": action, "evidenceIds": [],
                              "outcome": "No log records from that service exist before the commit, so nothing can be concluded."})
            else:
                found = bool(prior.matching)
                draft = EvidenceDraft(
                    type="Log", provider=AGENT_NAME,
                    title=truncate(f"{len(prior.matching)} matching error record(s) from {service} in the 24 hours before commit "
                                   f"{str(leader.commit)[:10]}", 300),
                    summary=truncate(f"{prior.records_in_window} records from {service} exist between {_ts(start)} and {_ts(end)}; "
                                     f"{len(prior.matching)} match the error pattern \"{pattern[:200]}\".", 2000),
                    reliability=RELIABILITY_PRESENCE if found else RELIABILITY_ABSENCE,
                    reliability_notes=("Targeted log query by the analyst. " + ("Matching records were found." if found else
                                       "Absence of matches is weaker evidence than a match.") + (DEMO_NOTE if origin == "Demo" else "")),
                    origin=origin, occurred_at=end,
                    metadata={"service": service, "pattern": pattern, "windowStart": _ts(start), "windowEnd": _ts(end),
                              "recordsInWindow": prior.records_in_window, "matchingRecordIds": [m["id"] for m in prior.matching[:20]],
                              "commit": leader.commit, "rank": 0},
                )
                stage_evidence.append(draft)
                row = EvidenceRow(str(draft.id), "Log", AGENT_NAME, draft.title, draft.reliability, origin, end, draft.metadata)
                (leader.contradicting if found else leader.supporting).append(row)
                if found:
                    leader.critique.append("Records with the same error pattern exist before the commit.")
                steps.append({"reason": reason, "action": action, "evidenceIds": [draft.id],
                              "outcome": (f"{len(prior.matching)} matching records found before the commit; this contradicts the hypothesis."
                                          if found else "No matching records before the commit, although the service was logging; "
                                          "this supports the hypothesis.")})

    # Critic: challenge every hypothesis and set its status.
    for d in drafts:
        if len(d.supporting) <= 1:
            d.critique.append("Supported by a single piece of evidence.")
        if all(e.type == "Commit" for e in d.supporting):
            d.critique.append("Only a time correlation: the commit is close to the incident.")
        if d.kind == "code_change" and not any(e.type == "Reproduction" for e in d.supporting + d.contradicting):
            d.missing.append("A test run that shows the failure at the commit and its absence before it.")
        if not d.services:
            d.missing.append("Which services are affected (no error group names one).")

    for d in drafts:
        reproduced = any(e.type == "Reproduction" for e in d.supporting)
        if d.score <= 0:
            d.status = "Rejected"
        elif reproduced and not d.contradicting and d.score >= SUPPORTED_MIN_SCORE:
            d.status = "Supported"
        elif d.contradicting or len(d.supporting) <= 1:
            d.status = "Challenged"
        else:
            d.status = "Proposed"

    ranked = sorted(drafts, key=_rank_key)
    hypotheses = []
    for rank, d in enumerate(ranked, start=1):
        hypotheses.append({
            "id": d.id, "rank": rank, "kind": d.kind, "explanation": d.explanation, "investigativeScore": d.score,
            "scoreRationale": d.rationale(), "supportingEvidenceIds": [e.id for e in d.supporting][:30],
            "contradictingEvidenceIds": [e.id for e in d.contradicting][:30], "affectedServices": d.services[:20],
            "verificationPlan": d.plan[:10], "status": d.status, "critique": [truncate(c, 500) for c in d.critique][:10],
            "missingEvidence": [truncate(m, 500) for m in dict.fromkeys(d.missing)][:10],
        })
    standing = [d for d in ranked if d.status != "Rejected"]
    if ranked and not standing:
        findings.append("No hypothesis is supported by the available evidence; every one is rejected.")
    elif ranked:
        top = standing[0]
        findings.append(truncate(f"Leading hypothesis ({top.kind.replace('_', ' ')}, score {top.score:.2f}, {top.status.lower()}): "
                                 f"{top.explanation}", 1000))
        if len(standing) > 1:
            findings.append(truncate(f"Runner-up ({standing[1].kind.replace('_', ' ')}, score {standing[1].score:.2f}): "
                                     f"{standing[1].explanation}", 1000))
    else:
        missing.append("Error groups, stack frames or commits to build a hypothesis from.")
    if not commits:
        missing.append("Commit history for the incident window (no repository evidence).")
    if not reproductions:
        missing.append("A test result that reproduces the failure.")
    if tests_output.get("status") == "unavailable":
        limitations.append("Tests were not run: " + truncate(str(tests_output.get("summary", "")), 300))
    if code_output.get("status") == "unavailable":
        limitations.append("Code was not analysed: " + truncate("; ".join(code_output.get("limitations") or []), 300))

    summary = (f"Formed {len(ranked)} competing hypothesis(es) from {len(evidence)} evidence item(s). "
               + (f"The leading one scores {ranked[0].score:.2f} and is {ranked[0].status.lower()}." if ranked else ""))
    output = AnalystCriticOutput.model_validate({
        **base, "status": "completed", "summary": summary, "findings": findings, "evidenceIds": [e.id for e in stage_evidence],
        "missingInformation": list(dict.fromkeys(missing))[:20], "limitations": limitations[:20], "hypotheses": hypotheses,
        "targetedSteps": steps,
    })
    return output, stage_evidence, ranked
