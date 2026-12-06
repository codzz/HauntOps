"""Sandbox rules: request validation, safe extraction, result parsing, and a real pytest run on a tiny archive."""

from __future__ import annotations

import base64
import io
import sys
import tarfile
import uuid
from pathlib import Path

import pytest

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import sandbox  # noqa: E402


def archive(files: dict[str, str], extra: list[tarfile.TarInfo] | None = None) -> bytes:
    buf = io.BytesIO()
    with tarfile.open(fileobj=buf, mode="w:gz") as tar:
        for name, text in files.items():
            data = text.encode("utf-8")
            info = tarfile.TarInfo(name)
            info.size = len(data)
            tar.addfile(info, io.BytesIO(data))
        for info in extra or []:
            tar.addfile(info)
    return buf.getvalue()


def request(runner: str = "pytest", target: str = "", data: bytes | None = None, **extra: object) -> dict[str, object]:
    body: dict[str, object] = {"schemaVersion": 1, "runId": str(uuid.uuid4()), "runner": runner, "target": target,
                               "archive": base64.b64encode(data if data is not None else archive({"a.txt": "x"})).decode()}
    body.update(extra)
    return body


@pytest.mark.parametrize("body, reason", [
    (request(runner="bash"), "not allowlisted"),
    (request(runner="pytest; rm -rf /"), "not allowlisted"),
    (request(target="../outside"), "repository-relative"),
    (request(target="/etc"), "repository-relative"),
    (request(target="-k evil"), "repository-relative"),
    (request(command="rm -rf /"), "exactly"),
    ({**request(), "archive": "not base64!"}, "base64"),
])
def test_requests_that_break_a_rule_are_rejected_without_running(body: dict[str, object], reason: str) -> None:
    result = sandbox.run(body)
    assert result["status"] == "rejected" and reason in result["limitations"][0]
    assert result["exitCode"] is None and result["tests"] is None


def test_archives_cannot_escape_the_work_directory(tmp_path: Path) -> None:
    with pytest.raises(sandbox.Rejected, match="escapes"):
        sandbox.extract(archive({"../evil.txt": "x"}), tmp_path)
    link = tarfile.TarInfo("link")
    link.type = tarfile.SYMTYPE
    link.linkname = "/etc/passwd"
    with pytest.raises(sandbox.Rejected, match="link or special"):
        sandbox.extract(archive({}, [link]), tmp_path)
    with pytest.raises(sandbox.Rejected, match="gzip tar"):
        sandbox.extract(b"plainly not a tar", tmp_path)
    assert not (tmp_path.parent / "evil.txt").exists()


def test_dotnet_and_pytest_summaries_are_parsed() -> None:
    dotnet = ("  Failed Shop.Tests.MapperTests.Falls_back [458 ms]\n"
              "Failed!  - Failed:     1, Passed:     1, Skipped:     0, Total:     2, Duration: 463 ms - Shop.Tests.dll (net10.0)\n")
    counts, failed = sandbox.parse_counts("dotnet-test", dotnet)
    assert counts == {"failed": 1, "passed": 1, "skipped": 0, "total": 2} and failed == ["Shop.Tests.MapperTests.Falls_back"]
    normal = ("  Failed Shop.Tests.MapperTests.Falls_back [5 ms]\n  Error Message:\n   System.NullReferenceException\n"
              "  Passed Shop.Tests.MapperTests.Copies [2 ms]\nTest Run Failed.\nTotal tests: 2\n     Passed: 1\n     Failed: 1\n"
              " Total time: 0.9868 Seconds\n")
    counts, failed = sandbox.parse_counts("dotnet-test", normal)
    assert counts == {"failed": 1, "passed": 1, "skipped": 0, "total": 2} and failed == ["Shop.Tests.MapperTests.Falls_back"]
    counts, _ = sandbox.parse_counts("dotnet-test", "Test Run Successful.\nTotal tests: 3\n     Passed: 3\n Total time: 1 s\n")
    assert counts == {"failed": 0, "passed": 3, "skipped": 0, "total": 3}
    py = "FAILED tests/test_x.py::test_a - KeyError: 'k'\n========= 2 failed, 1 passed, 1 skipped in 0.12s =========\n"
    counts, failed = sandbox.parse_counts("pytest", py)
    assert counts == {"passed": 1, "failed": 2, "skipped": 1, "total": 4} and failed == ["tests/test_x.py::test_a"]
    assert sandbox.parse_counts("pytest", "ImportError while loading conftest")[0] is None
    assert sandbox.classify(2, False, None) == "error"
    assert sandbox.classify(None, True, None) == "timed_out"


PROJECT = {
    "calc/__init__.py": "",
    "calc/ops.py": "def add(a, b):\n    return a + b\n",
    "tests/test_ops.py": "from calc.ops import add\n\ndef test_add():\n    assert add(2, 2) == 4\n\ndef test_add_negative():\n    assert add(-1, 1) == 0\n",
}


def test_a_real_pytest_run_reports_passes_and_failures() -> None:
    passed = sandbox.run(request(data=archive(PROJECT)))
    assert passed["status"] == "passed", passed["outputTail"]
    assert passed["tests"] == {"passed": 2, "failed": 0, "skipped": 0, "total": 2}

    broken = dict(PROJECT, **{"calc/ops.py": "def add(a, b):\n    return a * b\n"})
    failed = sandbox.run(request(data=archive(broken)))
    assert failed["status"] == "failed"
    assert failed["tests"]["failed"] == 1 and failed["failedTests"] == ["tests/test_ops.py::test_add_negative"]


def test_a_missing_target_is_rejected() -> None:
    result = sandbox.run(request(target="no/such/dir", data=archive(PROJECT)))
    assert result["status"] == "rejected" and "does not exist" in result["limitations"][0]
