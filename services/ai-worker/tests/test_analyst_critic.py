"""
Analyst and critic: hypotheses come only from stored evidence, the score is the documented arithmetic, and the
critic challenges what the evidence contradicts. Synthetic rows are test data; fixture runs are DEMO DATA.
"""

from __future__ import annotations

import json
import uuid
from datetime import UTC, datetime
from pathlib import Path
from typing import Any

import jsonschema
import psycopg

from hauntops_worker.agents.analyst_critic import EvidenceRow, PriorErrors, analyse
from hauntops_worker.config import Settings

from .conftest import CONTRACTS, FIXTURE_HEADS, one
from .test_code_investigator import investigate_fixture
from .test_test_runner import fake_sandbox, with_sandbox

SCHEMA = json.loads((CONTRACTS / "analyst-critic-output.schema.json").read_text(encoding="utf-8"))
COMMIT_AT = datetime(2026, 3, 1, 9, 40, tzinfo=UTC)


def row(type_: str, reliability: float, metadata: dict[str, Any], provider: str = "test", occurred_at: datetime | None = None,
        title: str = "test evidence") -> EvidenceRow:
    return EvidenceRow(str(uuid.uuid4()), type_, provider, title, reliability, "Live", occurred_at, metadata)


def scenario(first_seen: str = "2026-03-01T10:00:00+00:00", outcome: str | None = "reproduced") -> dict[str, Any]:
    group = row("Log", 0.9, {"kind": "error_group", "service": "billing", "pattern": "boom <n>", "firstSeen": first_seen},
                provider="log_investigator", title="40 records from billing")
    mapping = row("Analyzer", 0.85, {"frameMatch": {"symbol": {"qualifiedName": "billing.invoice.build"}}, "logEvidenceIds": [group.id]})
    suspect = row("Commit", 0.9, {"commit": "a" * 40, "touchesSuspects": ["billing.invoice.build"]}, occurred_at=COMMIT_AT,
                  title="Commit aaaaaaaaaa: change invoices")
    other = row("Commit", 0.9, {"commit": "b" * 40, "touchesSuspects": []}, occurred_at=COMMIT_AT, title="Commit bbbbbbbbbb: docs")
    rows = [group, mapping, suspect, other]
    repro = None
    if outcome:
        repro = row("Reproduction", {"reproduced": 0.95, "both_fail": 0.8, "both_pass": 0.7}[outcome],
                    {"outcome": outcome, "suspectCommit": "a" * 40})
        rows.append(repro)
    return {"rows": rows, "group": group, "mapping": mapping, "suspect": suspect, "other": other, "repro": repro}


def run(rows: list[EvidenceRow], prior: PriorErrors | None = None, incident_at: datetime | None = None) -> tuple[dict[str, Any], list[Any]]:
    output, evidence, _ = analyse(rows, code_output={"status": "completed"}, tests_output={"status": "completed"},
                                  errors_before=(lambda *_: prior) if prior else None, incident_at=incident_at)
    data = output.model_dump(mode="json")
    jsonschema.validate(data, SCHEMA)
    return data, evidence


def test_a_reproduced_code_change_leads_and_the_score_is_the_documented_sum() -> None:
    s = scenario()
    data, _ = run(s["rows"])
    top = data["hypotheses"][0]
    assert top["kind"] == "code_change" and top["status"] == "Supported" and top["rank"] == 1
    assert set(top["supportingEvidenceIds"]) == {s["suspect"].id, s["mapping"].id, s["group"].id, s["repro"].id}
    assert top["investigativeScore"] == round(0.9 + 0.85 + 0.9 + 0.95, 3)
    assert "Score = 3.60" in top["scoreRationale"]
    assert top["affectedServices"] == ["billing"]
    # Competing hypotheses are kept and challenged, not dropped.
    kinds = {h["kind"]: h for h in data["hypotheses"]}
    assert kinds["other_change"]["contradictingEvidenceIds"] == [s["mapping"].id]
    assert kinds["outside_repository"]["status"] == "Rejected"
    assert "not a probability" in data["scoring"]


def test_errors_that_predate_the_commit_challenge_the_code_change() -> None:
    s = scenario(first_seen="2026-03-01T08:00:00+00:00")
    data, _ = run(s["rows"])
    code = next(h for h in data["hypotheses"] if h["kind"] == "code_change")
    assert code["status"] == "Challenged" and s["group"].id in code["contradictingEvidenceIds"]
    assert any("already logged before this commit" in c for c in code["critique"])


def both_fail(symbol: str | None = None, **metadata: Any) -> tuple[dict[str, Any], str]:
    """The code_change hypothesis when tests fail at the suspect commit and its parent, and the id of that evidence.
    With a symbol, the parent's tests raised the error of the hypothesis's log group in it."""
    s = scenario(outcome="both_fail")
    s["repro"].metadata.update(metadata)
    if symbol:
        s["repro"].metadata["incidentAtParent"] = [{"logEvidenceId": s["group"].id, "symbol": symbol, "error": "KeyError: 'rate'"}]
    data, _ = run(s["rows"])
    return next(h for h in data["hypotheses"] if h["kind"] == "code_change"), s["repro"].id


def test_the_incident_error_in_the_parent_tests_contradicts_the_commit() -> None:
    code, repro = both_fail("billing.invoice.build", newlyFailing=["test_other"])
    assert repro in code["contradictingEvidenceIds"] and code["status"] == "Challenged"
    assert code["investigativeScore"] == round(0.9 + 0.85 + 0.9 - 0.8, 3)
    assert any("already occurs in the tests at the parent" in c for c in code["critique"])


def test_other_tests_that_fail_at_both_commits_are_not_counted() -> None:
    other_group = [{"logEvidenceId": str(uuid.uuid4()), "symbol": "billing.invoice.build", "error": "x"}]
    results = [both_fail(), both_fail("other.place"), both_fail(incidentAtParent=other_group), both_fail(newlyFailing=["test_total"])]
    for code, repro in results:
        assert repro not in code["contradictingEvidenceIds"] + code["supportingEvidenceIds"]
        assert code["investigativeScore"] == round(0.9 + 0.85 + 0.9, 3) and code["status"] == "Proposed"
        assert any("test run that shows the failure" in m for m in code["missingEvidence"])
    assert all(any("show nothing about this change" in c for c in code["critique"]) for code, _ in results[:3])
    assert any("flaky" in c for c in results[3][0]["critique"])


def test_a_commit_without_code_effect_takes_no_place_and_is_named() -> None:
    s = scenario()
    idle = [other_commit(c, 50) for c in "123"]
    for c in idle:
        c.metadata["noCodeEffect"] = True
    data, _ = run([*idle, *s["rows"]])
    assert [h["explanation"][7:8] for h in data["hypotheses"] if h["kind"] == "other_change"] == ["b"]
    note = next(lim for lim in data["limitations"] if "only comments, layout or the names of local variables" in lim)
    assert all(c * 10 in note for c in "123") and "b" * 10 not in note


def test_only_commits_without_code_effect_form_no_commit_hypothesis_and_the_output_says_why() -> None:
    s = scenario(outcome=None)
    s["other"].metadata["noCodeEffect"] = True
    data, _ = run([s["group"], s["mapping"], s["other"]])
    assert {h["kind"] for h in data["hypotheses"]} == {"outside_repository"}
    assert any("no hypothesis about a commit was formed" in lim for lim in data["limitations"])


def test_a_commit_the_failing_code_calls_loses_the_penalty_and_gains_nothing() -> None:
    s = scenario()
    s["other"].metadata["calledBySuspects"] = ["billing.rates.lookup"]
    data, _ = run(s["rows"])
    other = next(h for h in data["hypotheses"] if h["kind"] == "other_change")
    assert other["supportingEvidenceIds"] == [s["other"].id] and other["contradictingEvidenceIds"] == []
    assert other["investigativeScore"] == 0.9 and other["status"] == "Challenged"
    assert "changed billing.rates.lookup, which the failing code calls" in other["explanation"]
    assert not any("other code" in c for c in other["critique"])
    assert data["hypotheses"][0]["kind"] == "code_change"


def test_commits_the_failing_code_calls_are_chosen_first_then_the_most_recent() -> None:
    called = other_commit("1", 1)
    called.metadata["calledBySuspects"] = ["billing.rates.lookup"]
    rows = [other_commit("2", 10), other_commit("3", 20), other_commit("4", 30), called]
    mapping = scenario()["mapping"]
    for order in (rows, rows[::-1]):
        assert other_change_order([mapping, *order]) == ["1", "4", "3"]


def test_without_a_test_run_the_gap_is_named() -> None:
    data, _ = run(scenario(outcome=None)["rows"])
    code = next(h for h in data["hypotheses"] if h["kind"] == "code_change")
    assert code["status"] == "Proposed"
    assert any("test run that shows the failure" in m for m in code["missingEvidence"])
    assert "A test result that reproduces the failure." in data["missingInformation"]


def test_the_targeted_query_adds_evidence_and_respects_log_coverage() -> None:
    s = scenario()
    data, evidence = run(s["rows"], PriorErrors(records_in_window=120, matching=[]))
    assert len(evidence) == 1 and evidence[0].reliability == 0.6 and data["evidenceIds"] == [str(evidence[0].id)]
    assert str(evidence[0].id) in data["hypotheses"][0]["supportingEvidenceIds"]
    assert "supports the hypothesis" in data["targetedSteps"][0]["outcome"]

    data, evidence = run(s["rows"], PriorErrors(records_in_window=120, matching=[{"id": str(uuid.uuid4()), "loggedAt": "x"}]))
    code = next(h for h in data["hypotheses"] if h["kind"] == "code_change")
    assert str(evidence[0].id) in code["contradictingEvidenceIds"] and code["status"] == "Challenged"

    data, evidence = run(s["rows"], PriorErrors(records_in_window=0, matching=[]))
    assert evidence == [] and "nothing can be concluded" in data["targetedSteps"][0]["outcome"]


def other_commit(sha_char: str, minutes: int) -> EvidenceRow:
    return row("Commit", 0.9, {"commit": sha_char * 40, "touchesSuspects": []},
               occurred_at=COMMIT_AT.replace(minute=minutes), title=f"Commit {sha_char * 10}: change")


def other_change_order(rows: list[EvidenceRow]) -> list[str]:
    data, _ = run(rows)
    return [h["explanation"][7:8] for h in data["hypotheses"] if h["kind"] == "other_change"]


def test_tied_hypotheses_rank_the_most_recent_commit_first_whatever_the_input_order() -> None:
    older, newer = other_commit("c", 10), other_commit("d", 40)
    assert other_change_order([older, newer]) == ["d", "c"]
    assert other_change_order([newer, older]) == ["d", "c"]


def test_tied_hypotheses_with_the_same_commit_time_rank_by_commit_id() -> None:
    first, second = other_commit("e", 20), other_commit("f", 20)
    assert other_change_order([second, first]) == ["e", "f"]
    assert other_change_order([first, second]) == ["e", "f"]


def test_no_evidence_means_no_hypotheses() -> None:
    data, evidence = run([])
    assert data["status"] == "unavailable" and data["hypotheses"] == [] and evidence == []


def test_the_python_fixture_investigation_stores_ranked_hypotheses_with_evidence_links(
    conn: psycopg.Connection[Any], settings: Settings, repos_root: Path, monkeypatch: Any,
) -> None:
    requests: list[dict[str, Any]] = []
    configured = with_sandbox(settings, monkeypatch, fake_sandbox(requests, fail_marker='item["warehouse"]'))
    result = investigate_fixture(conn, configured, repos_root, "inventory-service", datetime(2026, 2, 6, 14, 30, tzinfo=UTC),
                                 "2026-02-06T14:00:00", "2026-02-06T15:00:00")
    investigation = result["ids"]["investigation"]
    run_row = one(conn, "SELECT status, output FROM agent_runs WHERE investigation_id = %s AND agent_name = 'analyst_critic'", investigation)
    jsonschema.validate(run_row["output"], SCHEMA)
    with conn.transaction(), conn.cursor() as cur:
        cur.execute("SELECT * FROM hypotheses WHERE investigation_id = %s ORDER BY rank", (investigation,))
        hypotheses = cur.fetchall()
        cur.execute("""SELECT he.relation, e.type, e.investigation_id FROM hypothesis_evidence he JOIN evidence e ON e.id = he.evidence_id
                       WHERE he.hypothesis_id = %s""", (hypotheses[0]["id"],))
        links = cur.fetchall()
    top = hypotheses[0]
    assert top["status"] == "Supported" and FIXTURE_HEADS["inventory-service"][:10] in top["explanation"]
    assert top["origin"] == "Demo"
    assert {link["type"] for link in links if link["relation"] == "Supporting"} >= {"Commit", "Analyzer", "Log", "Reproduction"}
    assert all(link["investigation_id"] == investigation for link in links)  # only this investigation's evidence is cited
    assert float(top["investigative_score"]) > float(hypotheses[1]["investigative_score"])
    # The targeted step searched the logs before the commit and found no earlier occurrence.
    assert "supports the hypothesis" in run_row["output"]["targetedSteps"][0]["outcome"]


def test_errors_are_not_called_outside_the_repository_when_the_repository_could_not_be_read() -> None:
    # Real run: GitHub's anonymous limit was used up, so no frame could be mapped. That says nothing about where the
    # errors start, so it must not score the "outside this repository" hypothesis at 0.90.
    group = row("Log", 0.9, {"kind": "error_group", "service": "ai-worker", "pattern": "TypeError <n>"},
                provider="log_investigator", title="12 records from ai-worker")
    output, _, _ = analyse([group], code_output={"status": "unavailable", "limitations": ["GitHub's limit is used up."]},
                           tests_output={"status": "unavailable", "summary": "no suspect commit"}, errors_before=None)
    data = output.model_dump(mode="json")
    jsonschema.validate(data, SCHEMA)
    outside = next(h for h in data["hypotheses"] if h["kind"] == "outside_repository")
    assert outside["supportingEvidenceIds"] == []
    assert outside["investigativeScore"] == 0
    assert any("could not be read" in c for c in outside["critique"])
    assert not any("outside this repository" in f for f in data["findings"] if f.startswith("Leading hypothesis"))
