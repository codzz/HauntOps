"""Prometheus metrics in investigations, against a fake Prometheus `query_range` API. Test data only; no network."""

from __future__ import annotations

import json
from datetime import UTC, datetime, timedelta
from typing import Any

import httpx
import jsonschema
import pytest
from pydantic import SecretStr

from hauntops_worker.agents.metrics_investigator import investigate
from hauntops_worker.metrics.prometheus import PrometheusClient

from .conftest import CONTRACTS

SCHEMA = json.loads((CONTRACTS / "metrics-investigator-output.schema.json").read_text(encoding="utf-8"))
START = datetime(2026, 12, 1, 8, 0, tzinfo=UTC)
ANCHOR = datetime(2026, 12, 1, 10, 0, tzinfo=UTC)
END = datetime(2026, 12, 1, 11, 0, tzinfo=UTC)
SERVER = "https://8.8.8.8:9090"


def _series(labels: dict[str, str], before: float, after: float, step: int = 60) -> dict[str, Any]:
    points = []
    t = START
    while t <= END:
        points.append([t.timestamp(), str(before if t < ANCHOR else after)])
        t += timedelta(seconds=step)
    return {"metric": labels, "values": points}


def _prometheus(result: list[dict[str, Any]] | None = None, *, result_type: str = "matrix", status: int = 200,
                calls: list[httpx.Request] | None = None) -> PrometheusClient:
    def handler(request: httpx.Request) -> httpx.Response:
        if calls is not None:
            calls.append(request)
        if status != 200:
            return httpx.Response(status)
        return httpx.Response(200, json={"status": "success", "data": {"resultType": result_type, "result": result or []}})
    return PrometheusClient(SERVER, "bearer", SecretStr("prom-test-not-real"), transport=httpx.MockTransport(handler))


def _run(client: PrometheusClient | None, queries: list[dict[str, str]], services: list[str] | None = None) -> tuple[dict[str, Any], list[Any]]:
    output, evidence = investigate(client, queries, services or ["checkout"], window_start=START, window_end=END, anchor=ANCHOR)
    data = output.model_dump(mode="json")
    jsonschema.validate(data, SCHEMA)
    assert sorted(data["evidenceIds"]) == sorted(str(e.id) for e in evidence)
    return data, evidence


def test_a_rise_after_the_anchor_is_a_finding_with_evidence() -> None:
    calls: list[httpx.Request] = []
    client = _prometheus([_series({"service": "checkout", "code": "500"}, 0.2, 4.0)], calls=calls)
    data, evidence = _run(client, [{"name": "5xx rate", "query": 'sum(rate(http_requests_total{service=~"{services}",code=~"5.."}[5m]))'}])

    assert data["status"] == "completed"
    assert data["queries"] == [{"name": "5xx rate", "series": 1, "changed": 1}]
    assert any("5xx rate" in f and "rose from 0.2 to 4" in f and "10:00" in f for f in data["findings"])
    (item,) = evidence
    assert item.type == "Metric" and item.provider == "metrics_investigator" and item.reliability == 0.85
    assert item.source_ref == "prometheus/5xx rate"
    series = item.metadata["series"][0]
    assert series["baseline"] == 0.2 and series["peak"] == 4.0 and series["labels"] == {"service": "checkout", "code": "500"}
    assert len(series["points"]) <= 60
    params = calls[0].url.params
    assert params["query"] == 'sum(rate(http_requests_total{service=~"checkout",code=~"5.."}[5m]))'
    assert float(params["start"]) == START.timestamp() and float(params["end"]) == END.timestamp()
    assert int(params["step"]) == 45  # three hours over 240 points
    assert calls[0].headers["authorization"] == "Bearer prom-test-not-real"


def test_a_flat_series_gives_no_change_but_is_still_evidence() -> None:
    data, evidence = _run(_prometheus([_series({"service": "checkout"}, 1.0, 1.1)]), [{"name": "Latency p95", "query": "x"}])
    assert data["queries"] == [{"name": "Latency p95", "series": 1, "changed": 0}]
    assert any("No clear change" in f and "Latency p95" in f for f in data["findings"])
    assert len(evidence) == 1


def test_a_rise_from_zero_counts() -> None:
    data, _ = _run(_prometheus([_series({}, 0.0, 3.0)]), [{"name": "Panics", "query": "x"}])
    assert data["queries"][0]["changed"] == 1


def test_nan_inf_and_non_matrix_results_are_noted() -> None:
    weird = _series({"service": "checkout"}, 1.0, 1.0)
    weird["values"][3][1] = "NaN"
    weird["values"][4][1] = "+Inf"
    data, _ = _run(_prometheus([weird]), [{"name": "Weird", "query": "x"}])
    assert any("NaN or infinite" in item for item in data["limitations"])

    data, evidence = _run(_prometheus([], result_type="scalar"), [{"name": "Scalar", "query": "x"}])
    assert evidence == []
    assert any("Scalar" in item and "range of series" in item for item in data["limitations"])


def test_no_series_is_a_missing_information_item() -> None:
    data, evidence = _run(_prometheus([]), [{"name": "Empty", "query": "x"}])
    assert evidence == [] and data["status"] == "completed"
    assert any("Empty" in item and "no series" in item for item in data["missingInformation"])


def test_without_prometheus_the_stage_is_unavailable() -> None:
    data, evidence = _run(None, [])
    assert data["status"] == "unavailable" and evidence == []
    assert "Prometheus" in data["limitations"][0]


def test_an_unreachable_prometheus_fails_with_the_reason() -> None:
    data, evidence = _run(_prometheus(status=503), [{"name": "A", "query": "x"}, {"name": "B", "query": "y"}])
    assert data["status"] == "failed" and evidence == []
    assert any("Prometheus answered HTTP 503" in e for e in data["errors"])


def test_series_and_point_caps() -> None:
    many = [_series({"pod": f"p{i}"}, 1.0, 1.0, step=10) for i in range(25)]
    data, evidence = _run(_prometheus(many), [{"name": "Pods", "query": "x"}])
    assert data["queries"][0]["series"] == 10
    assert any("25 series" in item for item in data["limitations"])
    assert len(evidence[0].metadata["series"]) == 10
    assert all(len(s["points"]) <= 60 for s in evidence[0].metadata["series"])


def test_a_private_prometheus_is_refused_unless_allowed() -> None:
    from hauntops_worker.logsources import SourceUnavailable

    with pytest.raises(SourceUnavailable, match="HAUNTOPS_ALLOW_PRIVATE_HOSTS"):
        PrometheusClient("https://10.1.2.3:9090", "none", None)


def test_open_prometheus_reads_this_projects_settings(conn: Any) -> None:
    import uuid as _uuid

    from hauntops_worker.metrics.prometheus import open_prometheus

    from .conftest import seed_job

    ids = seed_job(conn)
    other = seed_job(conn)
    assert open_prometheus(conn, ids["project"], None, False) == (None, [], None)
    queries = [{"name": "Up", "query": "up"}]
    with conn.transaction(), conn.cursor() as cur:
        cur.execute("""INSERT INTO integrations (id, project_id, kind, config, status, created_at, updated_at)
                       VALUES (%s, %s, 'Prometheus', %s::jsonb, 'NotTested', now(), now())""",
                    (_uuid.uuid4(), ids["project"], json.dumps({"baseUrl": SERVER, "auth": "none", "queries": queries})))
        cur.execute("""INSERT INTO integrations (id, project_id, kind, config, status, created_at, updated_at)
                       VALUES (%s, %s, 'Prometheus', %s::jsonb, 'NotTested', now(), now())""",
                    (_uuid.uuid4(), other["project"], json.dumps({"auth": "none", "queries": queries})))
    client, found, note = open_prometheus(conn, ids["project"], None, False)
    assert isinstance(client, PrometheusClient) and found == queries and note is None
    client, found, note = open_prometheus(conn, other["project"], None, False)
    assert client is None and note is not None and "incomplete" in note


class _Exploding:
    def query_range(self, *_: Any) -> Any:
        raise KeyError("odd")


def test_an_unexpected_error_in_prometheus_is_reported_not_raised() -> None:
    data, evidence = _run(_Exploding(), [{"name": "A", "query": "x"}])  # type: ignore[arg-type]
    assert data["status"] == "failed" and evidence == []
    assert any("its answer could not be used (KeyError)" in e for e in data["errors"])


@pytest.mark.parametrize("answer", [
    {"status": "success", "data": {"resultType": "matrix", "result": [{"metric": ["a"], "values": [[1e300, "1"]]}]}},
    {"status": "success", "data": {"resultType": "matrix", "result": "x"}},
    {"status": "success", "data": {"resultType": 5}},
])
def test_prometheus_answers_of_the_wrong_shape_never_raise_anything_but_source_unavailable(answer: object) -> None:
    from hauntops_worker.logsources import SourceUnavailable

    client = PrometheusClient(SERVER, "none", None, transport=httpx.MockTransport(lambda _: httpx.Response(200, json=answer)))
    try:
        client.query_range("up", START, END, 60)
    except SourceUnavailable:
        pass
