"""
Test runner.

Runs the repository's own tests in the sandbox at the suspect commit (the most recent commit that changed a
symbol named by the stack frames) and at its parent. HauntOps writes no tests and changes no code; it only runs
what the repository already contains. Every run is stored in test_runs, including runs that could not start.

The comparison is reported for what it is: if tests that pass at the parent fail at the suspect commit, that
commit changed the tested behaviour. It still does not prove the commit caused the production incident. When tests
fail at both commits, the evidence says whether a failed test at the parent raised the incident's own error.
"""

from __future__ import annotations

import uuid
from collections.abc import Callable
from dataclasses import dataclass
from typing import Any

from hauntops_worker.agents.code_investigator import LogSource
from hauntops_worker.contracts.generated.test_runner_output_schema import TestRunnerOutput
from hauntops_worker.db import Origin
from hauntops_worker.discovery import discover
from hauntops_worker.error_match import errors_of_failed_tests, incident_errors
from hauntops_worker.evidence import EvidenceDraft
from hauntops_worker.languages.runners import RunPlan, plan_runs
from hauntops_worker.repos import RepositoryAdapter, RepositoryUnavailable
from hauntops_worker.safety import redact, truncate
from hauntops_worker.sandbox_client import SandboxResult, SandboxUnreachable

AGENT_NAME = "test_runner"
MAX_ARCHIVE_BYTES = 50 * 1024 * 1024
EXCERPT_CHARS = 3000

RELIABILITY = {"reproduced": 0.95, "both_fail": 0.8, "both_pass": 0.7}
NOTES = ("Result of the repository's own tests, run by HauntOps in an isolated sandbox without network access. "
         "Tests show what the code does in the sandbox, not in production.")
DEMO_NOTE = " Demo fixture data, not live evidence."


@dataclass(frozen=True)
class RunRecord:
    """What the stage stores in test_runs for one execution attempt."""

    id: uuid.UUID
    role: str
    commit: str
    plan: RunPlan
    status: str
    result: SandboxResult | None
    error: str | None


RunSandbox = Callable[[uuid.UUID, str, str, bytes], SandboxResult]
StoreRun = Callable[[RunRecord, Origin], None]


def _base(status: str, summary: str, *, limitations: list[str], suspect: str | None = None, parent: str | None = None,
          missing: list[str] | None = None) -> dict[str, Any]:
    return {"schemaVersion": 1, "agent": AGENT_NAME, "status": status, "summary": summary, "findings": [],
            "evidenceIds": [], "missingInformation": missing or [], "limitations": limitations, "errors": [],
            "suspectCommit": suspect, "parentCommit": parent, "runs": []}


def _counts(r: RunRecord) -> str:
    if r.result is None:
        return r.error or r.status
    t = r.result.tests
    if t is None:
        return f"{r.result.status} (no test summary)"
    return f"{t.passed} passed, {t.failed} failed, {t.skipped} skipped"


def _all_failed_before(suspect: SandboxResult, parent: SandboxResult) -> bool:
    """Every failure at the suspect commit has a name, and the parent fails the same tests."""
    return (suspect.tests is not None and len(set(suspect.failed_tests)) == suspect.tests.failed
            and set(suspect.failed_tests) <= set(parent.failed_tests))


def _both_fail_findings(where: str, suspect: SandboxResult, parent: SandboxResult, newly_failing: list[str]) -> list[str]:
    if _all_failed_before(suspect, parent):
        return [f"The same tests in {where} fail at both the suspect commit and its parent. Their names do not show whether they "
                "fail for the same reason."]
    findings = [(f"Tests in {where} fail at both the suspect commit and its parent, so the comparison does not show what the "
                 "suspect commit changed.")]
    if newly_failing:
        findings.append(truncate("One run of each commit cannot show whether these tests passed before; they can be new, renamed, "
                                 "skipped at the parent or flaky. Reported as failed only at the suspect commit: "
                                 + ", ".join(newly_failing[:10]) + ".", 1000))
    return findings


def _incident_at_parent(code_output: dict[str, Any], suspect_sha: str, parent: RunRecord, logs: list[LogSource]) -> list[dict[str, Any]]:
    """The log evidence whose error a failed test at the parent already raised, in code the suspect commit changed."""
    if parent.result is None:
        return []
    changed = [(str(s["qualifiedName"]), str(s["path"])) for s in code_output.get("suspects") or []
               if suspect_sha in (s.get("changedBy") or [])]
    errors = errors_of_failed_tests(parent.result.output_tail, parent.plan.runner, parent.plan.target, parent.result.failed_tests)
    return incident_errors(errors, [(source.evidence_id, source.messages) for source in logs], changed)


def investigate(
    open_repo: Callable[[], RepositoryAdapter], *, code_output: dict[str, Any], run_sandbox: RunSandbox | None,
    store_run: StoreRun, logs: list[LogSource], project_origin: Origin,
) -> tuple[TestRunnerOutput, list[EvidenceDraft]]:
    suspects = [s for s in code_output.get("suspects") or [] if s.get("changedBy")]
    if code_output.get("status") != "completed" or not suspects:
        return TestRunnerOutput.model_validate(_base(
            "unavailable", "No tests were run: there is no suspect commit to test.",
            limitations=["The code investigator found no commit in the window that changed a symbol named by the stack frames."])), []
    if run_sandbox is None:
        return TestRunnerOutput.model_validate(_base(
            "unavailable", "No tests were run: the test sandbox is not configured.",
            limitations=["Not executed: HAUNTOPS_SANDBOX_URL is not set, so no test sandbox is available."])), []

    suspect_sha: str = suspects[0]["changedBy"][0]
    language: str = suspects[0]["language"]
    origin: Origin = "Demo" if project_origin == "Demo" else "Live"
    limitations: list[str] = []
    try:
        repo = open_repo()
        info = repo.commits(suspect_sha, None, None, 1)
        parent = info[0].parents[0] if info and info[0].parents else None
        plans, unsupported = plan_runs(discover(repo, suspect_sha))
    except RepositoryUnavailable as ex:
        return TestRunnerOutput.model_validate(_base("unavailable", "No tests were run: the repository could not be read.",
                                                     limitations=[str(ex)], suspect=suspect_sha)), []
    if unsupported:
        limitations.append(f"The sandbox has no runner for: {', '.join(unsupported)}.")
    preferred = [p for p in plans if p.language == language] or plans
    if not preferred:
        return TestRunnerOutput.model_validate(_base(
            "unavailable", "No tests were run: no test project the sandbox can run was found at the suspect commit.",
            limitations=limitations or ["No test framework was detected at the suspect commit."], suspect=suspect_sha,
            parent=parent, missing=["Automated tests for the code named by the stack frames."])), []
    plan = preferred[0]
    if len(preferred) > 1:
        limitations.append(f"{len(preferred)} test projects match; only {plan.target or 'the repository root'} was run.")
    if parent is None:
        limitations.append("The suspect commit has no parent, so there is no earlier version to compare against.")

    # The suspect and parent runs go one after the other: run at the same time, two copies of one repository's tests
    # would collide on fixed ports and temporary files, and a spurious failure would read as a regression.
    records: list[RunRecord] = []
    for role, sha in [("suspect", suspect_sha), ("parent", parent)]:
        if sha is None:
            continue
        run_id = uuid.uuid4()
        try:
            archive = repo.archive(sha, MAX_ARCHIVE_BYTES)
            result = run_sandbox(run_id, plan.runner, plan.target, archive)
            record = RunRecord(run_id, role, sha, plan, result.status, result, None)
        except (SandboxUnreachable, RepositoryUnavailable) as ex:
            record = RunRecord(run_id, role, sha, plan, "unreachable" if isinstance(ex, SandboxUnreachable) else "rejected",
                               None, str(ex))
        store_run(record, origin)
        records.append(record)
        if record.result is not None:
            limitations += [lim for lim in record.result.limitations if lim not in limitations]
        elif record.error:
            limitations.append(f"{role} run: {record.error}")

    runs = [{"testRunId": r.id, "commit": r.commit, "runner": r.plan.runner, "target": r.plan.target, "status": r.status,
             "passed": r.result.tests.passed if r.result and r.result.tests else None,
             "failed": r.result.tests.failed if r.result and r.result.tests else None} for r in records]
    if all(r.result is not None and r.status == "rejected" for r in records):  # for example a toolchain the sandbox lacks
        reasons = list(dict.fromkeys(lim for r in records if r.result for lim in r.result.limitations))
        return TestRunnerOutput.model_validate({
            **_base("unavailable", truncate(f"No tests were run: the sandbox refused {plan.runner}. " + " ".join(reasons), 2000),
                    limitations=limitations[:20], suspect=suspect_sha, parent=parent),
            "findings": ["No tests were run, so they say nothing for or against the suspect commit."], "runs": runs}), []

    findings: list[str] = []
    evidence: list[EvidenceDraft] = []
    by_role = {r.role: r for r in records}
    s, p = by_role.get("suspect"), by_role.get("parent")
    where = plan.target or "the repository root"

    outcome: str | None = None
    if s and s.status in ("passed", "failed") and p and p.status in ("passed", "failed"):
        outcome = {("failed", "passed"): "reproduced", ("failed", "failed"): "both_fail",
                   ("passed", "passed"): "both_pass"}.get((s.status, p.status))
    newly_failing = sorted(set(s.result.failed_tests) - set(p.result.failed_tests)) if (s and s.result and p and p.result) else []

    if outcome == "reproduced":
        findings.append(truncate(f"Tests in {where} fail at the suspect commit {suspect_sha[:10]} ({_counts(s)}) and pass at its "  # type: ignore[arg-type]
                                 f"parent {parent[:10]} ({_counts(p)}). The suspect commit changed the tested behaviour; "  # type: ignore[index,arg-type]
                                 "this supports, but does not prove, that it caused the incident.", 1000))
        if newly_failing:
            findings.append(truncate("Tests that fail only at the suspect commit: " + ", ".join(newly_failing[:10]) + ".", 1000))
    elif outcome == "both_fail":
        assert s is not None and s.result is not None and p is not None and p.result is not None
        findings += _both_fail_findings(where, s.result, p.result, newly_failing)
    elif outcome == "both_pass":
        findings.append(f"Tests in {where} pass at both the suspect commit and its parent. The existing tests do not cover the failure.")
    elif s and s.status == "failed" and p is None:
        findings.append(f"Tests in {where} fail at the suspect commit ({_counts(s)}); there is no parent to compare with.")
    else:
        findings.append("The test runs did not produce comparable results; see the limitations.")

    if outcome is not None or (s and s.status == "failed"):
        assert s is not None and s.result is not None
        title = {"reproduced": f"Tests fail at {suspect_sha[:10]} and pass at its parent",
                 "both_fail": f"Tests fail at {suspect_sha[:10]} and at its parent",
                 "both_pass": f"Tests pass at {suspect_sha[:10]} and at its parent"}.get(outcome or "", f"Tests fail at {suspect_sha[:10]}")
        evidence.append(EvidenceDraft(
            type="Reproduction", provider=AGENT_NAME, title=title,
            summary=truncate(f"{plan.runner} on {where}. Suspect {suspect_sha[:10]}: {_counts(s)}."
                             + (f" Parent {p.commit[:10]}: {_counts(p)}." if p else ""), 2000),
            reliability=RELIABILITY.get(outcome or "", 0.6), reliability_notes=NOTES + (DEMO_NOTE if origin == "Demo" else ""),
            origin=origin, source_ref=f"test_runs/{s.id}",
            excerpt=truncate(redact(s.result.output_tail[-EXCERPT_CHARS:]), EXCERPT_CHARS) or None,
            metadata={"outcome": outcome or "suspect_only", "runner": plan.runner, "target": plan.target, "plan": plan.reason,
                      "suspectCommit": suspect_sha, "parentCommit": parent, "testRunIds": [str(r.id) for r in records],
                      "failedAtSuspect": s.result.failed_tests[:20], "newlyFailing": newly_failing[:20],
                      "incidentAtParent": _incident_at_parent(code_output, suspect_sha, p, logs) if p and outcome == "both_fail" else [],
                      "rank": 0},
        ))

    executed = [r for r in records if r.result is not None and r.status not in ("rejected",)]
    summary = (f"Ran {plan.runner} on {where} at {len(executed)} of {len(records)} commit(s). " + findings[0])[:2000]
    output = TestRunnerOutput.model_validate({
        **_base("completed" if executed else "failed", summary, limitations=limitations[:20], suspect=suspect_sha, parent=parent),
        "findings": findings[:20], "evidenceIds": [e.id for e in evidence], "runs": runs,
        "errors": [] if executed else ["No test run completed in the sandbox."],
    })
    return output, evidence
