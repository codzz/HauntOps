"""
Log source adapters (Grafana Loki, Elastic, Azure Monitor) against fake servers that answer like the real APIs. No network.
All records and credentials are test data.
"""

from __future__ import annotations

import json
from datetime import UTC, datetime, timedelta
from urllib.parse import parse_qs, urlsplit

import httpx
import pytest
from pydantic import SecretStr

from hauntops_worker.logsources import SourceUnavailable
from hauntops_worker.logsources.azure_monitor import AzureMonitorSource
from hauntops_worker.logsources.elastic import ElasticSource
from hauntops_worker.logsources.loki import LokiSource
from hauntops_worker.logsources.query import kql_list, regex_alternation, render

START = datetime(2026, 12, 1, 10, 0, tzinfo=UTC)
END = START + timedelta(hours=1)
SERVER = "https://8.8.8.8:3100"


def _ns(dt: datetime) -> str:
    return str(int(dt.timestamp() * 1_000_000_000))


# ---- query placeholders ---------------------------------------------------------------------------------------------


def test_regex_and_kql_escaping_cannot_break_out() -> None:
    hostile = ['a"|.*', "pay\\ments", "ok"]
    alternation = regex_alternation(hostile)
    # Regex metacharacters are escaped, then the whole thing is safe inside a double-quoted LogQL/PromQL string.
    assert alternation == 'a\\"\\\\|\\\\.\\\\*|pay\\\\\\\\ments|ok'
    assert '"' not in alternation.replace('\\"', "")  # every quote is escaped, so it cannot end the string
    assert kql_list(hostile) == '"a\\"|.*","pay\\\\ments","ok"'
    assert regex_alternation([]) == ".+"
    assert kql_list([]) == ""


def test_render_replaces_every_placeholder() -> None:
    assert render("x{services}y{services}", "s") == "xsys"
    assert render("no placeholder", "s") == "no placeholder"


# ---- Loki -----------------------------------------------------------------------------------------------------------


def _loki_answer(request: httpx.Request) -> httpx.Response:
    return httpx.Response(200, json={"status": "success", "data": {"resultType": "streams", "result": [
        {"stream": {"service_name": "checkout", "level": "error"},
         "values": [[_ns(START + timedelta(minutes=5)), "Payment gateway timeout after 5000ms (test data)"]]},
        {"stream": {"service_name": "payments"},
         "values": [[_ns(START + timedelta(minutes=6)),
                     json.dumps({"level": "WARNING", "msg": "Retrying charge (test data)", "request_id": "req-7"})]]},
    ]}})


def test_loki_maps_streams_to_records_with_labels_and_json_lines() -> None:
    seen: list[httpx.Request] = []

    def handler(request: httpx.Request) -> httpx.Response:
        seen.append(request)
        return _loki_answer(request)

    source = LokiSource({"baseUrl": SERVER, "auth": "bearer", "query": '{service_name=~"{services}"}', "serviceLabel": "service_name",
                         "levelLabel": "level"}, SecretStr("loki-test-not-real"), transport=httpx.MockTransport(handler))
    result = source.pull(START, END, ["checkout", "payments"], limit=100)

    assert result.source == "loki" and not result.truncated
    first, second = result.records
    assert (first.service, first.level, first.message) == ("checkout", "Error", "Payment gateway timeout after 5000ms (test data)")
    assert first.logged_at == START + timedelta(minutes=5)
    assert (second.service, second.level, second.message, second.request_id) == ("payments", "Warn", "Retrying charge (test data)", "req-7")
    call = seen[0]
    assert call.url.path == "/loki/api/v1/query_range"
    params = parse_qs(urlsplit(str(call.url)).query)
    assert params["query"] == ['{service_name=~"checkout|payments"}']
    assert params["start"] == [_ns(START)] and params["end"] == [_ns(END)]
    assert params["limit"] == ["100"] and params["direction"] == ["forward"]
    assert call.headers["authorization"] == "Bearer loki-test-not-real"


def test_loki_marks_truncation_at_the_limit() -> None:
    source = LokiSource({"baseUrl": SERVER, "auth": "none", "query": "{job=\"x\"}"}, None, transport=httpx.MockTransport(_loki_answer))
    result = source.pull(START, END, [], limit=1)
    assert result.truncated and len(result.records) == 1


def test_source_record_id_is_stable_across_pulls() -> None:
    def pull() -> list[str]:
        source = LokiSource({"baseUrl": SERVER, "auth": "none", "query": "{job=\"x\"}"}, None, transport=httpx.MockTransport(_loki_answer))
        return [r.source_record_id for r in source.pull(START, END, [], limit=100).records]

    first = pull()
    assert first == pull()
    assert len(set(first)) == 2 and all(len(i) <= 200 for i in first)


def test_html_answer_raises_source_unavailable() -> None:
    def handler(_: httpx.Request) -> httpx.Response:
        return httpx.Response(200, text="<html>Sign in</html>", headers={"content-type": "text/html"})

    source = LokiSource({"baseUrl": SERVER, "auth": "none", "query": "{job=\"x\"}"}, None, transport=httpx.MockTransport(handler))
    with pytest.raises(SourceUnavailable, match="Loki"):
        source.pull(START, END, [], limit=10)


def test_refused_credential_is_named() -> None:
    source = LokiSource({"baseUrl": SERVER, "auth": "basic", "query": "{job=\"x\"}"}, SecretStr("u:p"),
                        transport=httpx.MockTransport(lambda _: httpx.Response(401)))
    with pytest.raises(SourceUnavailable, match="refused the credential") as raised:
        source.pull(START, END, [], limit=10)
    assert "u:p" not in str(raised.value)


def test_private_host_refused_unless_allowed() -> None:
    config = {"baseUrl": "https://10.0.0.5:3100", "auth": "none", "query": "{job=\"x\"}"}
    with pytest.raises(SourceUnavailable, match="HAUNTOPS_ALLOW_PRIVATE_HOSTS"):
        LokiSource(config, None)
    LokiSource(config, None, allow_private=True, transport=httpx.MockTransport(_loki_answer))


# ---- Elastic --------------------------------------------------------------------------------------------------------


def test_elastic_maps_ecs_fields_and_custom_fields() -> None:
    seen: list[httpx.Request] = []

    def handler(request: httpx.Request) -> httpx.Response:
        seen.append(request)
        return httpx.Response(200, json={"hits": {"total": {"value": 2}, "hits": [
            {"_index": "logs-2026.12.01", "_id": "a1", "_source": {"@timestamp": "2026-12-01T10:05:00Z", "message": "Payment gateway timeout (test data)",
                                      "log": {"level": "ERROR"}, "service": {"name": "checkout"}, "trace": {"id": "t-1"}}},
            {"_id": "a2", "_source": {"@timestamp": "2026-12-01T10:06:00.250+00:00", "message": "Charge ok (test data)",
                                      "log.level": "info", "service.name": "payments"}},
        ]}})

    config = {"baseUrl": SERVER, "auth": "apiKey", "index": "logs-*",
              "fields": {"timestamp": "@timestamp", "message": "message", "level": "log.level", "service": "service.name", "requestId": "trace.id"}}
    result = ElasticSource(config, SecretStr("ZWxhc3RpYzp0ZXN0"), transport=httpx.MockTransport(handler)).pull(START, END, ["checkout"], limit=100)

    first, second = result.records
    assert (first.service, first.level, first.request_id, first.source_record_id) == ("checkout", "Error", "t-1", "logs-2026.12.01:a1")
    assert (second.service, second.level) == ("payments", "Info")
    assert second.logged_at == datetime(2026, 12, 1, 10, 6, 0, 250000, tzinfo=UTC)
    call = seen[0]
    assert call.method == "POST" and call.url.path == "/logs-*/_search"
    assert call.headers["authorization"] == "ApiKey ZWxhc3RpYzp0ZXN0"
    body = json.loads(call.content)
    assert body["size"] == 101
    assert body["sort"] == [{"@timestamp": "asc"}]
    filters = body["query"]["bool"]["filter"]
    assert {"terms": {"service.name": ["checkout"]}} in filters
    assert filters[0]["range"]["@timestamp"]["gte"] == START.isoformat()


def test_elastic_truncates_and_skips_hits_without_a_timestamp() -> None:
    def handler(_: httpx.Request) -> httpx.Response:
        return httpx.Response(200, json={"hits": {"hits": [
            {"_id": "x", "_source": {"message": "no time"}},
            {"_id": "y", "_source": {"@timestamp": "2026-12-01T10:05:00Z", "message": "m1"}},
            {"_id": "z", "_source": {"@timestamp": "2026-12-01T10:05:01Z", "message": "m2"}},
        ]}})

    result = ElasticSource({"baseUrl": SERVER, "auth": "none", "index": "logs-*", "fields": {}}, None,
                           transport=httpx.MockTransport(handler)).pull(START, END, [], limit=1)
    assert result.truncated and [r.message for r in result.records] == ["m1"]
    assert any("without a timestamp" in n for n in result.notes)


# ---- Azure Monitor --------------------------------------------------------------------------------------------------


def test_azure_monitor_signs_in_and_maps_columns() -> None:
    seen: list[httpx.Request] = []

    def handler(request: httpx.Request) -> httpx.Response:
        seen.append(request)
        if request.url.host == "login.microsoftonline.com":
            return httpx.Response(200, json={"access_token": "eyJ.test", "expires_in": 3600})
        return httpx.Response(200, json={"tables": [{"name": "PrimaryResult",
                                                     "columns": [{"name": "timestamp"}, {"name": "level"}, {"name": "service"},
                                                                 {"name": "message"}, {"name": "requestId"}],
                                                     "rows": [["2026-12-01T10:05:00Z", "error", "checkout", "Timeout (test data)", "op-1"]]}]})

    config = {"tenantId": "11111111-1111-1111-1111-111111111111", "clientId": "22222222-2222-2222-2222-222222222222",
              "workspaceId": "33333333-3333-3333-3333-333333333333", "query": "AppTraces | where AppRoleName in (dynamic([{services}]))"}
    result = AzureMonitorSource(config, SecretStr("client-secret-test"), transport=httpx.MockTransport(handler)).pull(START, END, ["checkout"], limit=50)

    (record,) = result.records
    assert (record.service, record.level, record.request_id) == ("checkout", "Error", "op-1")
    token, query = seen
    assert token.url.path == "/11111111-1111-1111-1111-111111111111/oauth2/v2.0/token"
    assert b"client_secret=client-secret-test" in token.content
    body = json.loads(query.content)
    assert body["query"].startswith('AppTraces | where AppRoleName in (dynamic(["checkout"]))')
    assert body["query"].endswith("| take 51")
    assert body["timespan"] == f"{START.isoformat()}/{END.isoformat()}"
    assert query.headers["authorization"] == "Bearer eyJ.test"


def test_azure_monitor_needs_the_expected_columns() -> None:
    def handler(request: httpx.Request) -> httpx.Response:
        if request.url.host == "login.microsoftonline.com":
            return httpx.Response(200, json={"access_token": "eyJ.test"})
        return httpx.Response(200, json={"tables": [{"columns": [{"name": "TimeGenerated"}], "rows": []}]})

    config = {"tenantId": "t", "clientId": "c", "workspaceId": "w", "query": "AppTraces"}
    with pytest.raises(SourceUnavailable, match="timestamp, level, service and message"):
        AzureMonitorSource(config, SecretStr("s"), transport=httpx.MockTransport(handler)).pull(START, END, [], limit=5)


# ---- answers of the wrong shape, hostile text, limits (review fixes) ------------------------------------------------


@pytest.mark.parametrize("answer", [
    {"status": "success", "data": "x"},
    {"status": "success", "data": {"result": [{"stream": ["a"], "values": []}]}},
    {"status": "success", "data": {"result": [{"stream": {}, "values": 5}]}},
    {"status": "success", "data": {"result": [{"stream": {}, "values": [["9" * 400, "line"]]}]}},
    [1, 2, 3],
])
def test_loki_answers_of_the_wrong_shape_never_raise_anything_but_source_unavailable(answer: object) -> None:
    source = LokiSource({"baseUrl": SERVER, "auth": "none", "query": "{job=\"x\"}"}, None,
                        transport=httpx.MockTransport(lambda _: httpx.Response(200, json=answer)))
    try:
        result = source.pull(START, END, [], limit=10)
    except SourceUnavailable:
        return
    assert result.records == []


@pytest.mark.parametrize("answer", [{"hits": []}, {"hits": {"hits": [1, "x", {"_source": []}]}}, "text"])
def test_elastic_answers_of_the_wrong_shape_never_raise_anything_but_source_unavailable(answer: object) -> None:
    source = ElasticSource({"baseUrl": SERVER, "auth": "none", "index": "logs-*", "fields": {}}, None,
                           transport=httpx.MockTransport(lambda _: httpx.Response(200, json=answer)))
    try:
        result = source.pull(START, END, [], limit=10)
    except SourceUnavailable:
        return
    assert result.records == []


def test_azure_monitor_answers_of_the_wrong_shape_never_raise_anything_but_source_unavailable() -> None:
    def handler(request: httpx.Request) -> httpx.Response:
        if request.url.host == "login.microsoftonline.com":
            return httpx.Response(200, json={"access_token": "eyJ.test"})
        return httpx.Response(200, json={"tables": [{"columns": "x", "rows": {"a": 1}}]})

    config = {"tenantId": "t", "clientId": "c", "workspaceId": "w", "query": "AppTraces"}
    with pytest.raises(SourceUnavailable):
        AzureMonitorSource(config, SecretStr("s"), transport=httpx.MockTransport(handler)).pull(START, END, [], limit=5)


def test_loki_asks_for_exactly_the_limit_so_a_default_loki_accepts_it() -> None:
    seen: list[httpx.Request] = []

    def handler(request: httpx.Request) -> httpx.Response:
        seen.append(request)
        return _loki_answer(request)

    LokiSource({"baseUrl": SERVER, "auth": "none", "query": "{job=\"x\"}"}, None, transport=httpx.MockTransport(handler)).pull(START, END, [], limit=5000)
    assert seen[0].url.params["limit"] == "5000"


def test_elastic_record_ids_use_the_real_index_not_the_pattern() -> None:
    def handler(_: httpx.Request) -> httpx.Response:
        return httpx.Response(200, json={"hits": {"hits": [
            {"_index": ".ds-logs-app-2026.12.01-000001", "_id": "same", "_source": {"@timestamp": "2026-12-01T10:05:00Z", "message": "a"}},
            {"_index": ".ds-logs-web-2026.12.01-000001", "_id": "same", "_source": {"@timestamp": "2026-12-01T10:05:01Z", "message": "b"}},
        ]}})

    records = ElasticSource({"baseUrl": SERVER, "auth": "none", "index": "logs-*", "fields": {}}, None,
                            transport=httpx.MockTransport(handler)).pull(START, END, [], limit=10).records
    assert [r.source_record_id for r in records] == [".ds-logs-app-2026.12.01-000001:same", ".ds-logs-web-2026.12.01-000001:same"]


def test_a_server_that_trickles_its_answer_is_cut_off(monkeypatch: pytest.MonkeyPatch) -> None:
    from hauntops_worker.logsources import base

    clock = iter([0.0, 10.0, 70.0, 130.0, 190.0])
    monkeypatch.setattr(base.time, "monotonic", lambda: next(clock))

    class Trickle(httpx.SyncByteStream):
        def __iter__(self):  # type: ignore[no-untyped-def]
            yield from (b'{"status":', b'"success",', b'"data":', b"{}}")

    source = LokiSource({"baseUrl": SERVER, "auth": "none", "query": "{job=\"x\"}"}, None,
                        transport=httpx.MockTransport(lambda _: httpx.Response(200, stream=Trickle())))
    with pytest.raises(SourceUnavailable, match="took longer than 60 seconds"):
        source.pull(START, END, [], limit=10)


def test_clean_text_removes_nul_and_lone_surrogates() -> None:
    from hauntops_worker.logsources.base import clean

    assert clean("a\x00b\ud800c") == "ab�c"
    assert clean("plain") == "plain"
