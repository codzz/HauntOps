"""The analyst builds the deployment hypothesis from CI/CD records when they are connected. Test data only."""

from __future__ import annotations

import json
from datetime import UTC, datetime, timedelta
from typing import Any

import jsonschema

from hauntops_worker.agents.analyst_critic import analyse

from .conftest import CONTRACTS
from .test_analyst_critic import row, scenario

SCHEMA = json.loads((CONTRACTS / "analyst-critic-output.schema.json").read_text(encoding="utf-8"))
STARTED = datetime(2026, 3, 1, 10, 0, tzinfo=UTC)
READ = {"status": "completed", "complete": True, "anchor": STARTED.isoformat()}
NOT_CONNECTED = {"status": "unavailable"}


def deployment(minutes_before: int, status: str = "succeeded", commit: str = "c" * 40) -> Any:
    return row("Deployment", 0.9, {"kind": "deployment_run", "status": status, "commit": commit, "provider": "GitHub Actions",
                                   "pipeline": "Deploy", "runId": "7"},
               provider="deployment_investigator", occurred_at=STARTED - timedelta(minutes=minutes_before),
               title=f"GitHub Actions Deploy #7 {status}")


def run(rows: list[Any], deployments_output: dict[str, Any]) -> tuple[dict[str, Any], list[Any]]:
    output, evidence, _ = analyse(rows, code_output={"status": "completed"}, tests_output={"status": "completed"}, errors_before=None,
                                  incident_at=STARTED, deployments_output=deployments_output)
    data = output.model_dump(mode="json")
    jsonschema.validate(data, SCHEMA)
    return data, evidence


def hypothesis(data: dict[str, Any], kind: str) -> dict[str, Any] | None:
    return next((h for h in data["hypotheses"] if h["kind"] == kind), None)


def test_a_deployment_shortly_before_the_start_supports_the_deployment_hypothesis() -> None:
    s = scenario(outcome=None)
    deployed = deployment(30)
    data, _ = run([*s["rows"], deployed], READ)
    d = hypothesis(data, "deployment")
    assert d is not None
    assert deployed.id in d["supportingEvidenceIds"]
    assert "30 minutes before" in d["explanation"]
    assert not any("keyword match" in c for c in d["critique"])
    assert not any("Deployment records" in m for m in d["missingEvidence"])


def test_a_deployment_long_before_the_start_is_not_enough() -> None:
    s = scenario(outcome=None)
    data, _ = run([*s["rows"], deployment(5 * 60)], READ)
    assert hypothesis(data, "deployment") is None


def test_the_deployed_suspect_commit_supports_the_code_change() -> None:
    s = scenario(outcome=None)
    deployed = deployment(30, commit="a" * 40)  # the suspect commit of the scenario
    data, _ = run([*s["rows"], deployed], READ)
    code = hypothesis(data, "code_change")
    assert code is not None and deployed.id in code["supportingEvidenceIds"]


def test_keyword_markers_are_contradicted_when_ci_cd_shows_no_deployment_that_day() -> None:
    s = scenario(outcome=None)
    marker = row("Log", 0.5, {"kind": "deploy_keywords"}, provider="log_investigator", title="Records mentioning a deployment")
    data, evidence = run([*s["rows"], marker], READ)
    d = hypothesis(data, "deployment")
    assert d is not None and d["contradictingEvidenceIds"]
    (absence,) = [e for e in evidence if e.metadata.get("kind") == "no_deployment"]
    assert absence.type == "Deployment" and str(absence.id) in d["contradictingEvidenceIds"]
    assert any("no successful deployment" in c.lower() for c in d["critique"])


def test_without_ci_cd_the_keyword_hypothesis_is_unchanged() -> None:
    s = scenario(outcome=None)
    marker = row("Log", 0.5, {"kind": "deploy_keywords"}, provider="log_investigator", title="Records mentioning a deployment")
    data, evidence = run([*s["rows"], marker], NOT_CONNECTED)
    d = hypothesis(data, "deployment")
    assert d is not None and d["contradictingEvidenceIds"] == []
    assert any("keyword match" in c for c in d["critique"])
    assert any("Deployment records" in m for m in d["missingEvidence"])
    assert evidence == []


def test_no_absence_claim_when_a_connected_source_was_not_read_in_full() -> None:
    s = scenario(outcome=None)
    marker = row("Log", 0.5, {"kind": "deploy_keywords"}, provider="log_investigator", title="Records mentioning a deployment")
    data, evidence = run([*s["rows"], marker], {"status": "completed", "complete": False, "anchor": STARTED.isoformat()})
    d = hypothesis(data, "deployment")
    assert d is not None and d["contradictingEvidenceIds"] == [] and evidence == []
    assert any("not all connected CI/CD sources" in m for m in d["missingEvidence"])


def test_the_absence_window_is_the_one_the_deployment_stage_read() -> None:
    s = scenario(outcome=None)
    marker = row("Log", 0.5, {"kind": "deploy_keywords"}, provider="log_investigator", title="Records mentioning a deployment")
    read_anchor = STARTED - timedelta(hours=3)
    _, evidence = run([*s["rows"], marker], {"status": "completed", "complete": True, "anchor": read_anchor.isoformat()})
    (absence,) = evidence
    assert _iso(read_anchor - timedelta(hours=24)) in absence.summary and _iso(read_anchor) in absence.summary


def _iso(dt: datetime) -> str:
    return dt.isoformat(timespec="seconds")


def test_the_suspect_commit_link_counts_once_and_never_after_the_start() -> None:
    s = scenario(outcome=None)
    runs = [deployment(m, commit="a" * 40) for m in (40, 30, 20)]
    after = deployment(-15, commit="a" * 40)
    data, _ = run([*s["rows"], *runs, after], READ)
    code = hypothesis(data, "code_change")
    linked = [i for i in code["supportingEvidenceIds"] if i in {r.id for r in [*runs, after]}]  # type: ignore[index]
    assert linked == [runs[2].id]


def test_a_default_branch_run_is_not_claimed_as_a_deployment() -> None:
    s = scenario(outcome=None)
    lint = row("Deployment", 0.6, {"kind": "deployment_run", "status": "succeeded", "commit": "c" * 40, "matchedBy": "default_branch"},
               provider="deployment_investigator", occurred_at=STARTED - timedelta(minutes=10), title="GitHub Actions Lint #5 succeeded")
    data, _ = run([*s["rows"], lint], READ)
    d = hypothesis(data, "deployment")
    assert d is not None and any("not confirmed to be a deployment" in c for c in d["critique"])
