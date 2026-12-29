"""
Naming an outside cause: a log message is recognised only when it reports a standard failure of another system, and the
analyst quotes it, cites it and scores it like any other evidence. Synthetic messages are test data.
"""

from __future__ import annotations

from datetime import UTC, datetime, timedelta
from typing import Any

import pytest

from hauntops_worker.agents.log_investigator import LogRow, investigate
from hauntops_worker.outside_cause import find_outside_failure

from .test_analyst_critic import row, run

START = datetime(2026, 3, 1, 10, 0, tzinfo=UTC)


@pytest.mark.parametrize(("message", "what", "quoted"), [
    ("java.io.IOException: No space left on device\n\tat java.io.FileOutputStream.writeBytes(Native Method)", "disk", "No space left on device"),
    ("Error: getaddrinfo ENOTFOUND mail.internal\n    at GetAddrInfoReqWrap.onlookup [as oncomplete] (node:dns:107:26)", "host name", "ENOTFOUND"),
    ("ssl.SSLCertVerificationError: [SSL: CERTIFICATE_VERIFY_FAILED] certificate has expired", "secure connection", "CERTIFICATE_VERIFY_FAILED"),
    ("dial tcp 10.0.0.9:5432: connect: connection refused", "refused", "connection refused"),
    ("System.Net.Sockets.SocketException (10054): Connection reset by peer", "dropped", "Connection reset by peer"),
    ("psycopg.OperationalError: FATAL: remaining connection slots are reserved", "database", "remaining connection slots"),
    ("Microsoft.Data.SqlClient.SqlException (0x80131904): A network-related or instance-specific error occurred", "database", "SqlException"),
    ("requests.exceptions.HTTPError: 503 Server Error: Service Unavailable for url: /v1/quote", "error response", "503"),
    ("Shipping API returned HTTP 502", "error response", "502"),
    ("requests.exceptions.ConnectTimeout: HTTPSConnectionPool(host='quotes.internal', port=443)", "timed out", "ConnectTimeout"),
    ("httpx.ReadTimeout: The read operation timed out", "timed out", "ReadTimeout"),
    ("java.net.SocketTimeoutException: Read timed out", "timed out", "Read timed out"),
    ("SupplierError: supplier API answered 401 Unauthorized", "refused access", "401"),
    ("System.Net.Http.HttpRequestException: Response status code does not indicate success: 403 (Forbidden).", "refused access", "403"),
    ("Amazon.S3.AmazonS3Exception: Access Denied (Service: S3, Status: 403, Error code: AccessDenied)", "refused access", "AccessDenied"),
    ("psycopg.OperationalError: FATAL: password authentication failed for user \"app\"", "refused access", "password authentication failed"),
    ("GeocodingException: geocoding provider answered 429 Too Many Requests", "limit", "429"),
    ("google.api_core.exceptions.ResourceExhausted: 429 Quota exceeded for quota metric", "limit", "Quota exceeded"),
    ("KafkaJSProtocolError: This server is not the leader for that topic-partition", "cluster", "not the leader"),
    ("MongoServerError: not primary", "cluster", "not primary"),
    ("READONLY You can't write against a read only replica.", "cluster", "read only replica"),
    ("Read replica is 90 seconds behind the primary", "copy", "90 seconds behind"),
    ("System.Text.Json.JsonException: '<' is an invalid start of a value. Path: $", "web page", "invalid start of a value"),
    ("SyntaxError: Unexpected token '<', \"<!DOCTYPE \"... is not valid JSON", "web page", "Unexpected token"),
])
def test_standard_failures_of_other_systems_are_recognised_and_quoted(message: str, what: str, quoted: str) -> None:
    failure = find_outside_failure(message)
    assert failure is not None
    assert what in failure["what"] and quoted in failure["quote"]


@pytest.mark.parametrize("message", [
    "System.NullReferenceException: Object reference not set to an instance of an object.",
    "KeyError: 'region_code'",
    "Microsoft.Data.SqlClient.SqlException (0x80131904): Invalid column name 'Region'.",
    "GET /orders returned 503 in 40ms",
    "GET /orders/503 500 12ms",
    "GET /account 401 3ms",
    "POST /login 429 2ms",
    # This service's own permission check, not another system's.
    "org.springframework.security.access.AccessDeniedException: Access Denied",
    # The same text comes from an empty request body, so it does not show that another system answered wrongly.
    "json.decoder.JSONDecodeError: Expecting value: line 1 column 1 (char 0)",
    "System.Text.Json.JsonException: 'a' is an invalid start of a value. Path: $",
    "Payment supplier answered 400 Bad Request",
    "ValueError: team has no leader",
    # Only a stack frame mentions the network; the error itself does not.
    "ValueError: bad quantity\n  at Shop.ConnectionRefusedHandler.Connection refused()",
])
def test_errors_of_the_code_itself_are_not_called_outside_failures(message: str) -> None:
    assert find_outside_failure(message) is None


def test_the_quote_is_the_root_error_not_the_first_line() -> None:
    failure = find_outside_failure("Checkout failed\njava.lang.RuntimeException: order not saved\n\tat shop.Orders.save(Orders.java:9)\n"
                                   "Caused by: java.net.ConnectException: Connection refused")
    assert failure is not None and failure["quote"] == "Caused by: java.net.ConnectException: Connection refused"


def test_a_long_line_keeps_the_part_that_names_the_failure() -> None:
    failure = find_outside_failure("x" * 900 + " ECONNREFUSED 10.0.0.1:80")
    assert failure is not None and "ECONNREFUSED" in failure["quote"] and len(failure["quote"]) <= 200


def test_a_shortened_quote_says_so() -> None:
    failure = find_outside_failure("Connection refused " + "x" * 400)
    assert failure is not None and failure["quote"].endswith("…") and len(failure["quote"]) <= 200


def log_rows(message: str, count: int = 3, level: str = "error") -> list[LogRow]:
    return [LogRow(f"{level}-{i}", START + timedelta(seconds=i), level, "billing", message, None, "app", None, "Live") for i in range(count)]


LAG = "Read replica is 90 seconds behind the primary"


def investigated(rows: list[LogRow]) -> list[Any]:
    _, evidence = investigate(rows, window_start=START, window_end=START + timedelta(hours=1), project_id="p",
                              project_has_logs=True, truncated=False)
    return evidence


def test_without_errors_a_repeated_warning_about_another_system_becomes_evidence() -> None:
    [warning] = investigated([*log_rows(LAG, level="warn"), *log_rows("Cache is cold", level="warn")])
    assert warning.metadata["kind"] == "warning_group" and "90 seconds behind" in warning.metadata["outsideFailure"]["quote"]
    assert warning.metadata["recordCount"] == 3 and warning.reliability < 0.9


def test_a_warning_seen_once_or_twice_is_not_evidence() -> None:
    assert investigated(log_rows(LAG, 2, "warn")) == []


def test_with_errors_warnings_are_not_grouped() -> None:
    kinds = [e.metadata["kind"] for e in investigated([*log_rows("boom"), *log_rows(LAG, level="warn")])]
    assert kinds == ["error_group"]


def test_the_log_investigator_records_the_failure_with_its_status_and_without_secrets() -> None:
    _, evidence = investigate(log_rows("Charge failed\nQuote API returned HTTP 503 password=hunter2secret"), window_start=START,
                              window_end=START + timedelta(hours=1), project_id="p", project_has_logs=True, truncated=False)
    failure = evidence[0].metadata["outsideFailure"]
    assert "HTTP 503" in failure["quote"] and "hunter2secret" not in failure["quote"]


def test_the_log_investigator_records_nothing_for_an_ordinary_error() -> None:
    _, evidence = investigate(log_rows("KeyError: 'region'"), window_start=START, window_end=START + timedelta(hours=1),
                              project_id="p", project_has_logs=True, truncated=False)
    assert "outsideFailure" not in evidence[0].metadata


REFUSED = {"what": "a network connection was refused", "quote": "connect ECONNREFUSED 10.0.0.1:80"}


def group(count: int, failure: dict[str, str] | None = None, pattern: str = "boom", *, first: datetime | None = None,
          kind: str = "error_group") -> Any:
    metadata = {"kind": kind, "service": "billing", "pattern": pattern, "recordCount": count}
    if first:
        metadata["firstSeen"] = first.isoformat()
    return row("Log", 0.9, metadata | ({"outsideFailure": failure} if failure else {}), provider="log_investigator")


def mapping_for(log: Any) -> Any:
    return row("Analyzer", 0.85, {"frameMatch": {"symbol": {"qualifiedName": "billing.client.call"}}, "logEvidenceIds": [log.id]})


def outside(rows: list[Any], **kwargs: Any) -> dict[str, Any]:
    data, _ = run(rows, **kwargs)
    return next(h for h in data["hypotheses"] if h["kind"] == "outside_repository")


def test_the_outside_hypothesis_names_the_failure_and_quotes_the_log() -> None:
    h = outside([group(40, REFUSED)])
    assert "a network connection was refused" in h["explanation"] and "ECONNREFUSED" in h["explanation"]


def test_the_quoted_log_is_cited_even_when_its_frames_map_into_the_code() -> None:
    log = group(40, REFUSED)
    mapping = mapping_for(log)
    h = outside([log, mapping])
    assert h["supportingEvidenceIds"] == [log.id] and h["contradictingEvidenceIds"] == [mapping.id]
    assert h["investigativeScore"] == round(0.9 - 0.85, 3)


def test_the_quoted_log_is_counted_once() -> None:
    log = group(40, REFUSED)
    assert outside([log])["investigativeScore"] == 0.9


def test_a_small_background_failure_is_not_named_as_the_cause() -> None:
    main = group(100)
    assert "ECONNREFUSED" not in outside([main, group(5, REFUSED, "other")])["explanation"]


def test_without_a_recognised_failure_the_wording_names_nothing() -> None:
    assert "The log says" not in outside([group(40)])["explanation"]


LONG_BEFORE, JUST_BEFORE = START - timedelta(hours=2), START - timedelta(minutes=2)


def test_errors_that_were_there_long_before_the_incident_do_not_hide_a_new_failure() -> None:
    h = outside([group(400, first=LONG_BEFORE), group(40, REFUSED, "new", first=JUST_BEFORE)], incident_at=START)
    assert "ECONNREFUSED" in h["explanation"]


def test_a_small_failure_beside_a_larger_new_error_is_still_background() -> None:
    h = outside([group(400, first=JUST_BEFORE), group(40, REFUSED, "new", first=JUST_BEFORE)], incident_at=START)
    assert "ECONNREFUSED" not in h["explanation"]


def test_a_small_failure_that_was_there_long_before_is_still_background() -> None:
    h = outside([group(400, first=LONG_BEFORE), group(40, REFUSED, "old", first=LONG_BEFORE)], incident_at=START)
    assert "ECONNREFUSED" not in h["explanation"]


BEHIND = {"what": "a database copy was behind", "quote": LAG}


def test_a_new_warning_names_the_cause_when_there_are_no_errors() -> None:
    warning = group(40, BEHIND, first=JUST_BEFORE, kind="warning_group")
    h = outside([warning], incident_at=START)
    assert LAG in h["explanation"] and h["supportingEvidenceIds"] == [warning.id]


def test_a_warning_that_was_there_long_before_names_nothing() -> None:
    data, _ = run([group(40, BEHIND, first=LONG_BEFORE, kind="warning_group")], incident_at=START)
    assert [h for h in data["hypotheses"] if h["kind"] == "outside_repository"] == []
