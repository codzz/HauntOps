"""The deployment investigator turns CI/CD runs around the incident start into Deployment evidence. Test data only."""

from __future__ import annotations

import json
from datetime import UTC, datetime, timedelta
from typing import Any

import jsonschema

from hauntops_worker.agents.deployment_investigator import investigate
from hauntops_worker.deployments.base import DeploymentRun
from hauntops_worker.logsources import SourceUnavailable

from .conftest import CONTRACTS

SCHEMA = json.loads((CONTRACTS / "deployment-investigator-output.schema.json").read_text(encoding="utf-8"))
START = datetime(2026, 12, 1, 8, 0, tzinfo=UTC)
ANCHOR = datetime(2026, 12, 1, 10, 0, tzinfo=UTC)
END = datetime(2026, 12, 1, 11, 0, tzinfo=UTC)


def _run(run_id: str, minutes_before: float, status: str = "succeeded", commit: str | None = "a" * 40) -> DeploymentRun:
    at = ANCHOR - timedelta(minutes=minutes_before)
    return DeploymentRun("GitHub Actions", "Deploy", run_id, status, commit, "main", at - timedelta(minutes=5),
                         None if status == "running" else at, f"https://github.com/acme/shop/actions/runs/{run_id}")


class Fake:
    name = "github-actions"

    def __init__(self, runs: list[DeploymentRun] | Exception) -> None:
        self._runs = runs
        self.asked: tuple[datetime, datetime] | None = None

    def runs(self, start: datetime, end: datetime, limit: int) -> list[DeploymentRun]:
        self.asked = (start, end)
        if isinstance(self._runs, Exception):
            raise self._runs
        return self._runs


def _investigate(sources: list[Any], notes: list[str] | None = None) -> tuple[dict[str, Any], list[Any]]:
    output, evidence = investigate(sources, window_start=START, window_end=END, anchor=ANCHOR, open_notes=notes or [])
    data = output.model_dump(mode="json")
    jsonschema.validate(data, SCHEMA)
    assert sorted(data["evidenceIds"]) == sorted(str(e.id) for e in evidence)
    return data, evidence


def test_keeps_the_last_five_successes_failures_in_the_hour_before_and_the_first_run_after() -> None:
    runs = [_run(str(i), 60 * i + 30) for i in range(1, 8)]  # seven successes, 1.5 h to 7.5 h before
    runs += [_run("f1", 20, "failed"), _run("f2", 90, "failed"), _run("r1", 5, "running"), _run("after1", -10), _run("after2", -30)]
    source = Fake(runs)
    data, evidence = _investigate([source])

    kept = {e.metadata["runId"] for e in evidence}
    assert kept == {"1", "2", "3", "4", "5", "f1", "r1", "after1"}
    assert source.asked == (ANCHOR - timedelta(hours=24), END)
    assert data["status"] == "completed" and data["sources"] == [{"name": "GitHub Actions", "runs": 12, "kept": 8}]
    item = next(e for e in evidence if e.metadata["runId"] == "1")
    assert item.type == "Deployment" and item.provider == "deployment_investigator" and item.reliability == 0.9
    assert item.metadata["kind"] == "deployment_run" and item.metadata["commit"] == "a" * 40 and item.metadata["status"] == "succeeded"
    assert item.source_ref == "https://github.com/acme/shop/actions/runs/1"
    running = next(e for e in evidence if e.metadata["runId"] == "r1")
    assert running.reliability == 0.6
    assert any("Last successful run before the incident" in f and "90 minutes before" in f for f in data["findings"])
    assert any("failed" in f and "f1" in f for f in data["findings"])


def test_no_success_in_the_day_before_is_a_finding() -> None:
    data, evidence = _investigate([Fake([_run("x", -15)])])
    assert any("No successful run in the 24 hours before" in f for f in data["findings"])
    assert len(evidence) == 1


def test_without_sources_the_stage_is_unavailable_and_explains_why() -> None:
    data, evidence = _investigate([])
    assert data["status"] == "unavailable" and evidence == []
    assert "No CI/CD source is connected" in data["limitations"][0]
    data, _ = _investigate([], ["Jenkins was not read: its saved settings are incomplete."])
    assert data["status"] == "unavailable" and "Jenkins was not read" in data["limitations"][-1]


def test_one_failing_source_is_a_limitation_and_all_failing_is_failed() -> None:
    ok = Fake([_run("1", 30)])
    broken = Fake(SourceUnavailable("Jenkins answered HTTP 500."))
    broken.name = "jenkins"
    data, evidence = _investigate([ok, broken])
    assert data["status"] == "completed" and len(evidence) == 1
    assert any("Jenkins answered HTTP 500" in item for item in data["limitations"])

    odd = Fake(KeyError("x"))
    data, evidence = _investigate([broken, odd])
    assert data["status"] == "failed" and evidence == []
    assert any("could not be used (KeyError)" in e for e in data["errors"])


def test_a_run_without_times_or_commit_is_kept_safely() -> None:
    bare = DeploymentRun("Jenkins", "deploy", "9", "other", None, None, None, None, None)
    data, evidence = _investigate([Fake([bare, _run("1", 30)])])
    assert data["status"] == "completed"
    assert {e.metadata["runId"] for e in evidence} == {"1"}  # a run with no time cannot be placed around the start


# ---- review fixes ---------------------------------------------------------------------------------------------------


def test_complete_only_when_every_connected_source_was_read_in_full() -> None:
    data, _ = _investigate([Fake([_run("1", 30)])])
    assert data["complete"] is True and data["anchor"] == ANCHOR.isoformat().replace("+00:00", "Z")

    broken = Fake(SourceUnavailable("Jenkins answered HTTP 403."))
    broken.name = "jenkins"
    data, _ = _investigate([Fake([_run("1", 30)]), broken])
    assert data["status"] == "completed" and data["complete"] is False

    data, _ = _investigate([Fake([_run("1", 30)])], ["Jenkins was not read: HAUNTOPS_ENCRYPTION_KEY is not set."])
    assert data["complete"] is False

    full = Fake([_run("1", 30)])
    full.truncated = True  # type: ignore[attr-defined]
    data, _ = _investigate([full])
    assert data["complete"] is False
    assert any("more runs than one page" in item for item in data["limitations"])


def test_the_runs_nearest_the_start_survive_across_sources() -> None:
    far = [Fake([_run(f"{n}{i}", 60 * 20 + i) for i in range(10)]) for n in ("a", "b", "c")]
    near = Fake([_run("near", 30)])
    data, evidence = _investigate([*far, near])
    kept = {e.metadata["runId"] for e in evidence}
    assert "near" in kept
    assert any("near" in f and "30 minutes before" in f for f in data["findings"] if f.startswith("Last successful run"))


def test_the_newest_troubled_runs_are_kept() -> None:
    runs = [_run(f"f{i}", 55 - i * 4, "failed") for i in range(14)]  # failures from 55 to 3 minutes before
    _, evidence = _investigate([Fake(runs)])
    assert "f13" in {e.metadata["runId"] for e in evidence}


def test_pulled_text_is_cleaned_before_it_is_stored() -> None:
    nul = chr(0)
    dirty = DeploymentRun("Jenkins", "deploy", "1", "succeeded", "a" * 39 + nul, "main" + nul, ANCHOR - timedelta(minutes=40),
                          ANCHOR - timedelta(minutes=30), "https://ci/1" + nul + chr(0xD800))
    _, (item,) = _investigate([Fake([dirty])])
    blob = json.dumps(item.metadata) + item.summary + item.title + str(item.source_ref)
    assert nul not in blob and "\\u0000" not in blob and "\\ud800" not in blob


def test_runs_matched_only_by_the_default_branch_are_marked_and_weigh_less() -> None:
    run = DeploymentRun("GitHub Actions", "Lint", "5", "succeeded", "a" * 40, "main", ANCHOR - timedelta(minutes=20),
                        ANCHOR - timedelta(minutes=10), None, matched_by="default_branch")
    _, (item,) = _investigate([Fake([run])])
    assert item.metadata["matchedBy"] == "default_branch" and item.reliability == 0.6
    assert "not confirmed to be a deployment" in (item.reliability_notes or "").lower()
