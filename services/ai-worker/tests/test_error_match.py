"""Whether a failing test raised the error of the incident. Synthetic output and log messages, test data only."""

from __future__ import annotations

from typing import Any

import pytest

from hauntops_worker.error_match import errors_of_failed_tests, incident_errors

PYTEST = """\
_______________________ test_total _______________________

    def test_total():
>       handle({})

tests/test_invoice.py:5:
_ _ _ _ _ _ _ _ _ _ _ _ _ _
billing/api.py:9: in handle
    return build(item)
_ _ _ _ _ _ _ _ _ _ _ _ _ _

item = {}

    def build(item):
>       return item["rate"]
E       KeyError: 'rate'

billing/invoice.py:12: KeyError
------------------------------ Captured log call -------------------------------
ERROR    mail:mail.py:3 failed
Traceback (most recent call last):
  File "/w/billing/invoice.py", line 30, in build
KeyError: 'smtp'
=========== short test summary info ===========
FAILED tests/test_invoice.py::test_total - KeyError: 'rate'
"""
DOTNET = """\
  Passed Shop.Tests.Other [1 ms]
  Failed Shop.Tests.Totals [3 ms]
  Error Message:
   System.NullReferenceException : Object reference not set to an instance of an object.
  Stack Trace:
     at Billing.Invoice.Build(Item i) in /work/src/Invoice.cs:line 12
   at Shop.Tests.Totals() in /work/tests/Totals.cs:line 7
"""
JEST = """\
PASS src/billing.test.ts
  ● Console

    console.error
      TypeError: Cannot read properties of undefined (reading 'x')
          at total (/w/src/billing.ts:3:1)

FAIL src/mail.test.ts
  ● mail › sends

    TypeError: Cannot read properties of undefined (reading 'items')

      3 | code

      at send (src/mail.ts:4:3)
      at Object.<anonymous> (src/mail.test.ts:9:1)

Test Suites: 1 failed, 1 passed, 2 total
"""
PY_LOG = ('invoice failed\nTraceback (most recent call last):\n  File "/app/billing/invoice.py", line 12, in build\n'
          "KeyError: 'rate'")
PY_SYMBOL = ("billing.invoice.build", "billing/invoice.py")
PY_FAILED = ["tests/test_invoice.py::test_total"]
E_LINE = "E       KeyError: 'rate'"


def jest(symbol: tuple[str, str], log: str, *, output: str = JEST, failed: str = "mail › sends", target: str = "") -> bool:
    return bool(incident_errors(errors_of_failed_tests(output, "jest", target, [failed]), [("log-1", [log])], [symbol]))


def py(*messages: str, output: str = PYTEST) -> list[dict[str, Any]]:
    return incident_errors(errors_of_failed_tests(output, "pytest", "", PY_FAILED), [("log-1", list(messages))], [PY_SYMBOL])


def test_the_same_error_at_the_same_line_is_reported_with_its_log_evidence() -> None:
    assert py(PY_LOG) == [{"logEvidenceId": "log-1", "symbol": "billing.invoice.build", "error": "KeyError: 'rate'"}]


def test_a_dotnet_failure_matches_a_trace_logged_on_several_lines_or_one() -> None:
    log = ("System.NullReferenceException: Object reference not set to an instance of an object.\n"
           "   at Billing.Invoice.Build(Item i) in /build/src/Invoice.cs:line 12")
    errors = errors_of_failed_tests(DOTNET, "dotnet-test", "", ["Shop.Tests.Totals"])
    for message in (log, "Request failed. " + log.replace("\n  ", "")):
        assert incident_errors(errors, [("log-1", [message])], [("Billing.Invoice.Build", "src/Invoice.cs")])


def test_a_jest_failure_matches_from_the_folder_the_tests_ran_in() -> None:
    log = "TypeError: Cannot read properties of undefined (reading 'items')\n    at send (/app/src/mail.ts:4:9)"
    assert jest(("send", "src/mail.ts"), log)
    assert jest(("send", "web/src/mail.ts"), log, target="web")
    assert not jest(("send", "api/src/mail.ts"), log, target="web")
    assert not jest(("send", "src/mail.ts"), log.replace("items", "tax"))


def test_an_error_logged_by_a_passing_test_is_not_a_test_failure() -> None:
    log = "TypeError: Cannot read properties of undefined (reading 'x')\n    at total (/app/src/billing.ts:3:1)"
    assert not jest(("total", "src/billing.ts"), log)


def test_logs_captured_from_a_failing_test_are_not_its_failure() -> None:
    assert not py(PY_LOG.replace("line 12", "line 30").replace("rate", "smtp"))


def test_only_failures_of_tests_reported_as_failed_are_read() -> None:
    assert errors_of_failed_tests(PYTEST, "pytest", "", ["tests/test_invoice.py::test_other"]) == []
    assert errors_of_failed_tests(PYTEST, "go-test", "", PY_FAILED) == []  # a format that is not read


@pytest.mark.parametrize("path", ["node_modules/lib/index.js", "node_modules/lib/src/index.js", "/w/node_modules/lib/src/index.js",
                                  "other/src/index.js"])
def test_a_function_with_the_same_name_in_another_file_is_not_the_code(path: str) -> None:
    output = f"  ● a\n\n    TypeError: x is not iterable\n\n      at Object.run ({path}:3:1)\n"
    assert not jest(("run", "src/index.js"), f"TypeError: x is not iterable\n    at run (/app/{path}:3:1)", output=output, failed="a")


@pytest.mark.parametrize("change", [
    ("KeyError: 'rate'", "KeyError: 'customer_id'"),
    ("KeyError: 'rate'", "KeyError: 'rate' of item 5"),  # the log says more
    ("KeyError: 'rate'", "ValueError: 'rate'"),
    ("KeyError: 'rate'", "MissingKeyError: 'rate'"),
    ("KeyError: 'rate'", "retry failed (KeyError) see above"),
    ("KeyError: 'rate'", "KeyError"),
    ("line 12", "line 13"),
    ("in build", "in rebuild"),
    ("billing/invoice.py", "shipping/invoice.py"),
])
def test_anything_different_in_the_log_is_no_match(change: tuple[str, str]) -> None:
    assert py(PY_LOG) and not py(PY_LOG.replace(*change))


@pytest.mark.parametrize(("error", "logged"), [
    ("IndexError: index 7 out of range", "IndexError: index 2 out of range"),
    ("ValueError: Invalid", "ValueError: Invalid currency code for account"),
    ("RateError: failed", "RateError: failed at step 3"),
    ("TimeoutError", "TimeoutError: payment gateway did not answer"),
    ("TimeoutError", "TimeoutError"),  # no message on either side
])
def test_messages_must_be_present_and_equal(error: str, logged: str) -> None:
    assert not py(PY_LOG.replace("KeyError: 'rate'", logged), output=PYTEST.replace(E_LINE, f"E       {error}"))


def test_a_chained_or_multi_line_test_error_is_not_compared() -> None:
    assert not py(PY_LOG, output=PYTEST.replace(E_LINE, f"{E_LINE}\nE       more"))


def test_the_error_of_the_next_test_does_not_belong_to_this_one() -> None:
    following = "_________ test_next[a b] _________\n\n" + E_LINE
    assert not py(PY_LOG, output=PYTEST.replace(E_LINE, following))


def test_every_record_of_a_log_group_must_show_the_error() -> None:
    assert not py(PY_LOG, PY_LOG.replace("'rate'", "'customer_id'"))
    assert not py()


def test_a_failed_call_to_another_system_is_left_out_because_the_sandbox_has_no_network() -> None:
    error = "OSError: connect ECONNREFUSED 10.0.0.5:5432"
    assert not py(PY_LOG.replace("KeyError: 'rate'", error), output=PYTEST.replace(E_LINE, f"E       {error}"))


def test_the_stored_error_is_redacted() -> None:
    error = "ConfigError: password=hunter2secret"
    found = py(PY_LOG.replace("KeyError: 'rate'", error), output=PYTEST.replace(E_LINE, f"E       {error}"))
    assert found and "hunter2secret" not in str(found)


@pytest.mark.parametrize(("output", "runner", "failed"), [
    (PYTEST.replace("invoice.py:12:", f"invoice.py:{'9' * 5000}:"), "pytest", PY_FAILED),
    (JEST.replace("mail.ts:4:", f"mail.js:{'9' * 5000}:"), "jest", ["mail › sends"]),
    (DOTNET.replace("line 12", f"line {'9' * 5000}"), "dotnet-test", ["Shop.Tests.Totals"]),
])
def test_an_impossible_line_number_is_no_frame(output: str, runner: str, failed: list[str]) -> None:
    errors = errors_of_failed_tests(output, runner, "", failed)
    assert all(frame.line < 10**9 for error in errors for frame in error.frames)
