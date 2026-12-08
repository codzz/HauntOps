"""Metric evidence and the metrics stage's limitations reach the incident report. Test data only."""

from __future__ import annotations

import uuid
from datetime import UTC, datetime

from hauntops_worker.agents.analyst_critic import EvidenceRow
from hauntops_worker.agents.report import IncidentInfo, build

STARTED = datetime(2026, 12, 1, 10, 0, tzinfo=UTC)
PEAK = datetime(2026, 12, 1, 10, 4, tzinfo=UTC)


def _build(evidence: list[EvidenceRow], stage_outputs: dict[str, dict]) -> dict:
    incident = IncidentInfo(uuid.uuid4(), uuid.uuid4(), "Checkout errors (test data)", "High", STARTED, STARTED)
    _, content, _ = build(incident, evidence=evidence, source_refs={e.id: e.metadata.get("ref") for e in evidence}, analyst_output={},
                          stage_outputs=stage_outputs, test_runs=[], similar=[], now=STARTED)
    return content.model_dump(mode="json")


def test_a_metric_that_rose_is_on_the_timeline_and_a_flat_one_is_not() -> None:
    rose = EvidenceRow(str(uuid.uuid4()), "Metric", "metrics_investigator", 'Prometheus "5xx rate": 1 of 1 series rose after the incident start',
                       0.85, "Live", PEAK, {"kind": "metric_query", "name": "5xx rate", "series": [{"rose": True, "peakAt": PEAK.isoformat()}]})
    flat = EvidenceRow(str(uuid.uuid4()), "Metric", "metrics_investigator", 'Prometheus "Latency": no clear change in 1 series',
                       0.85, "Live", STARTED, {"kind": "metric_query", "name": "Latency", "series": [{"rose": False}]})
    content = _build([rose, flat], {})
    labels = [t["label"] for t in content["timeline"]]
    assert any(label.startswith('Metric rose: Prometheus "5xx rate"') for label in labels)
    assert not any("Latency" in label for label in labels)


def test_metrics_stage_limitations_and_missing_information_are_reported() -> None:
    content = _build([], {"metrics_investigator": {"limitations": ["No Prometheus is connected to this project."],
                                                   "missingInformation": ["Metrics for the affected services."]}})
    assert "metrics investigator: No Prometheus is connected to this project." in content["limitations"]
    assert "Metrics for the affected services." in content["unknowns"]


def test_deployment_runs_are_on_the_timeline() -> None:
    ok = EvidenceRow(str(uuid.uuid4()), "Deployment", "deployment_investigator", "GitHub Actions Deploy #7 succeeded", 0.9, "Live",
                     PEAK, {"kind": "deployment_run", "status": "succeeded"})
    bad = EvidenceRow(str(uuid.uuid4()), "Deployment", "deployment_investigator", "Jenkins deploy #3 failed", 0.9, "Live",
                      STARTED, {"kind": "deployment_run", "status": "failed"})
    labels = [t["label"] for t in _build([ok, bad], {})["timeline"]]
    assert "Deployed: GitHub Actions Deploy #7 succeeded" in labels
    assert "Pipeline failed: Jenkins deploy #3 failed" in labels


def test_a_run_not_listed_as_a_deployment_is_labelled_a_pipeline() -> None:
    lint = EvidenceRow(str(uuid.uuid4()), "Deployment", "deployment_investigator", "GitHub Actions Lint #5 succeeded", 0.6, "Live",
                       PEAK, {"kind": "deployment_run", "status": "succeeded", "matchedBy": "default_branch"})
    labels = [t["label"] for t in _build([lint], {})["timeline"]]
    assert "Pipeline succeeded: GitHub Actions Lint #5 succeeded" in labels


def test_a_rejected_hypothesis_is_not_reported_as_the_leading_one() -> None:
    incident = IncidentInfo(uuid.uuid4(), uuid.uuid4(), "Worker errors (test data)", "High", STARTED, STARTED)
    rejected = {"rank": 1, "id": str(uuid.uuid4()), "kind": "outside_repository", "status": "Rejected", "investigativeScore": 0,
                "scoreRationale": "Supporting: 0. Contradicting: 0. Score = 0.00.", "explanation": "The errors originate outside this repository.",
                "supportingEvidenceIds": [], "contradictingEvidenceIds": [], "verificationPlan": [], "missingEvidence": []}
    _, content, _ = build(incident, evidence=[], source_refs={}, analyst_output={"hypotheses": [rejected]}, stage_outputs={},
                          test_runs=[], similar=[], now=STARTED)
    data = content.model_dump(mode="json")
    assert data["leadingHypothesis"] is None
    assert "outside this repository" not in data["headline"]
    assert data["hypotheses"][0]["status"] == "Rejected"  # still listed, with its status
