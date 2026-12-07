"""
Metrics investigator.

Runs the project's Prometheus queries over the investigation window. Deterministic: no model is called, and every
reported change is computed from the values Prometheus returned.

- Anchor: when the incident started (else one third into the window). Baseline: the median before the anchor. Peak: the
  highest value at or after it.
- A series "rose" when peak >= 2 x baseline and the rise is at least 5% of the peak, or the baseline is 0 and the peak is
  above 0. That is a time correlation, reported as such, never a cause.
- Each query that returned series becomes one Metric evidence row, changed or not: a flat error rate is evidence too.
"""

from __future__ import annotations

import math
import statistics
from dataclasses import dataclass
from datetime import datetime
from typing import Any, Protocol

from hauntops_worker.contracts.generated.metrics_investigator_output_schema import MetricsInvestigatorOutput
from hauntops_worker.evidence import EvidenceDraft
from hauntops_worker.logsources.base import SourceUnavailable
from hauntops_worker.logsources.query import regex_alternation, render
from hauntops_worker.metrics.prometheus import QueryResult, Series
from hauntops_worker.safety import truncate

AGENT_NAME = "metrics_investigator"
MAX_QUERIES = 10
MAX_SERIES = 10
MAX_STORED_POINTS = 60
TARGET_POINTS = 240
MIN_STEP_SECONDS = 15
RISE_FACTOR = 2.0
MIN_RISE_SHARE = 0.05
RELIABILITY = 0.85
NOTES = "Values returned by Prometheus for the configured query. What they mean depends on the query."


class MetricsClient(Protocol):
    def query_range(self, promql: str, start: datetime, end: datetime, step_seconds: int) -> QueryResult: ...


@dataclass(frozen=True)
class _Analysed:
    series: Series
    baseline: float | None
    peak: float | None
    peak_at: datetime | None
    rose: bool

    @property
    def ratio(self) -> float:
        if self.peak is None:
            return 0.0
        if not self.baseline:
            return math.inf if self.peak > 0 else 0.0
        return self.peak / self.baseline


def _num(v: float | None) -> str:
    return "no value" if v is None else f"{v:.4g}"


def _ts(dt: datetime) -> str:
    return dt.isoformat(timespec="seconds")


def _labels(labels: dict[str, str]) -> str:
    return "{" + ", ".join(f'{k}="{v}"' for k, v in sorted(labels.items())) + "}" if labels else "(no labels)"


def _analyse(series: Series, anchor: datetime) -> _Analysed:
    before = [v for t, v in series.points if t < anchor]
    after = [(t, v) for t, v in series.points if t >= anchor]
    baseline = statistics.median(before) if before else None
    if not after:
        return _Analysed(series, baseline, None, None, False)
    peak_at, peak = max(after, key=lambda p: (p[1], -p[0].timestamp()))
    if baseline is None:
        rose = False
    elif baseline <= 0:
        rose = peak > 0
    else:
        rose = peak >= RISE_FACTOR * baseline and (peak - baseline) >= MIN_RISE_SHARE * peak
    return _Analysed(series, baseline, peak, peak_at, rose)


def _downsample(points: list[tuple[datetime, float]]) -> list[list[Any]]:
    k = max(1, math.ceil(len(points) / MAX_STORED_POINTS))
    return [[_ts(t), v] for t, v in points[::k]][:MAX_STORED_POINTS]


def _step(start: datetime, end: datetime) -> int:
    return max(MIN_STEP_SECONDS, math.ceil((end - start).total_seconds() / TARGET_POINTS))


def investigate(
    client: MetricsClient | None, queries: list[dict[str, str]], services: list[str], *, window_start: datetime, window_end: datetime,
    anchor: datetime | None, open_note: str | None = None,
) -> tuple[MetricsInvestigatorOutput, list[EvidenceDraft]]:
    base: dict[str, Any] = {"schemaVersion": 1, "agent": AGENT_NAME, "timeWindow": {"start": window_start, "end": window_end}}
    if client is None:
        reason = open_note or ("No Prometheus is connected to this project. Connect it on the Integrations page to compare "
                               "metrics with the incident time.")
        return MetricsInvestigatorOutput.model_validate({
            **base, "status": "unavailable", "summary": "No metrics were read.", "findings": [], "evidenceIds": [],
            "missingInformation": ["Metrics (error rate, latency, saturation) for the affected services."],
            "limitations": [reason], "errors": [], "queries": []}), []

    if anchor is None or not window_start < anchor <= window_end:
        anchor = window_start + (window_end - window_start) / 3
    step = _step(window_start, window_end)
    findings: list[str] = []
    limitations: list[str] = []
    missing: list[str] = []
    errors: list[str] = []
    evidence: list[EvidenceDraft] = []
    summaries: list[dict[str, Any]] = []
    if not queries:
        missing.append("Prometheus is connected but has no queries. Add them on the Integrations page.")
    if len(queries) > MAX_QUERIES:
        limitations.append(f"Only the first {MAX_QUERIES} Prometheus queries were run.")
    alternation = regex_alternation(services)

    for q in queries[:MAX_QUERIES]:
        name = truncate(str(q["name"]), 80)
        promql = render(str(q["query"]), alternation)
        try:
            result = client.query_range(promql, window_start, window_end, step)
        except SourceUnavailable as ex:
            errors.append(truncate(f'"{name}": {ex}', 1000))
            continue
        except Exception as ex:  # noqa: BLE001 - an answer of an unexpected shape is an error of this query, never a failed job
            errors.append(truncate(f'"{name}": its answer could not be used ({type(ex).__name__}).', 1000))
            continue
        for note in result.notes:
            limitations.append(truncate(f'Prometheus query "{name}" {note}' + ("." if "instead of" not in note else ", so it was not analysed."), 1000))
        if not result.series:
            if not any("instead of" in n for n in result.notes):
                missing.append(truncate(f'Prometheus query "{name}" returned no series in the window.', 500))
            summaries.append({"name": name, "series": 0, "changed": 0})
            continue
        analysed = sorted((_analyse(s, anchor) for s in result.series), key=lambda a: (-a.ratio, _labels(a.series.labels)))
        if len(analysed) > MAX_SERIES:
            limitations.append(f'Prometheus query "{name}" returned {len(analysed)} series; the {MAX_SERIES} with the largest rise were analysed.')
            analysed = analysed[:MAX_SERIES]
        changed = [a for a in analysed if a.rose]
        summaries.append({"name": name, "series": len(analysed), "changed": len(changed)})
        for a in changed[:3]:
            findings.append(truncate(
                f"{name} {_labels(a.series.labels)} rose from {_num(a.baseline)} to {_num(a.peak)} at {_ts(a.peak_at)} "  # type: ignore[arg-type]
                f"(incident start {_ts(anchor)}). A time correlation, not proof of cause.", 1000))
        if not changed:
            findings.append(truncate(f"No clear change in {name} across {len(analysed)} series after {_ts(anchor)}.", 1000))
        evidence.append(EvidenceDraft(
            type="Metric", provider=AGENT_NAME,
            title=truncate(f'Prometheus "{name}": ' + (f"{len(changed)} of {len(analysed)} series rose after the incident start"
                                                      if changed else f"no clear change in {len(analysed)} series"), 300),
            summary=truncate(f"Query {promql} over {_ts(window_start)} to {_ts(window_end)} at a {step}-second step. "
                             f"{len(changed)} of {len(analysed)} series rose clearly after {_ts(anchor)}.", 2000),
            reliability=RELIABILITY, reliability_notes=NOTES, origin="Live", source_ref=f"prometheus/{name}",
            occurred_at=changed[0].peak_at if changed else anchor,
            excerpt="\n".join(f"{_labels(a.series.labels)}: before {_num(a.baseline)}, peak {_num(a.peak)}"
                              + (f" at {_ts(a.peak_at)}" if a.peak_at else "") + (" (rose)" if a.rose else "") for a in analysed),
            metadata={"kind": "metric_query", "name": name, "query": promql, "step": step, "anchor": _ts(anchor),
                      "series": [{"labels": a.series.labels, "baseline": a.baseline, "peak": a.peak,
                                  "peakAt": _ts(a.peak_at) if a.peak_at else None, "rose": a.rose,
                                  "points": _downsample(a.series.points)} for a in analysed]},
        ))

    ran = len(queries[:MAX_QUERIES])
    status = "failed" if ran > 0 and len(errors) == ran else "completed"
    rose = sum(s["changed"] for s in summaries)
    summary = (f"Prometheus could not be read for any of the {ran} queries." if status == "failed" else
               f"Ran {ran} Prometheus queries between {_ts(window_start)} and {_ts(window_end)}; {rose} series rose clearly after {_ts(anchor)}.")
    return MetricsInvestigatorOutput.model_validate({
        **base, "status": status, "summary": summary, "findings": findings[:20], "evidenceIds": [e.id for e in evidence],
        "missingInformation": missing[:20], "limitations": limitations[:20], "errors": errors[:20], "queries": summaries}), evidence
