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
    assert sandbox.classify(0, False, None) == "error"  # exit 0 without a summary is not a pass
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


@pytest.mark.parametrize("env, expected", [
    ({"SANDBOX_MAX_CONCURRENT": "3"}, 3), ({"SANDBOX_MAX_CONCURRENT": "8"}, 8), ({"SANDBOX_MAX_CONCURRENT": "1"}, 1),
    ({"SANDBOX_MAX_CONCURRENT": "0"}, 1), ({"SANDBOX_MAX_CONCURRENT": "9"}, 1), ({"SANDBOX_MAX_CONCURRENT": "x"}, 1), ({}, 1),
])
def test_the_number_of_runs_at_once_is_configurable_within_bounds(env: dict[str, str], expected: int) -> None:
    assert sandbox.max_concurrent(env) == expected


SLOW = {"tests/test_slow.py": "import time\n\ndef test_slow():\n    time.sleep(1.5)\n"}


def test_two_runs_proceed_at_the_same_time_in_their_own_directories(monkeypatch: pytest.MonkeyPatch) -> None:
    import threading
    import time

    monkeypatch.setattr(sandbox, "_LOCK", threading.BoundedSemaphore(2))
    seen: list[Path] = []
    real_execute = sandbox.execute

    def spy(runner: object, ctx: object) -> object:
        seen.append(ctx.workdir)  # type: ignore[attr-defined]
        return real_execute(runner, ctx)  # type: ignore[arg-type]

    monkeypatch.setattr(sandbox, "execute", spy)
    results: list[dict[str, object]] = []
    started = time.monotonic()
    threads = [threading.Thread(target=lambda: results.append(sandbox.run(request(data=archive(SLOW))))) for _ in range(2)]
    for t in threads:
        t.start()
    for t in threads:
        t.join()
    elapsed = time.monotonic() - started
    assert [r["status"] for r in results] == ["passed", "passed"], [r["outputTail"] for r in results]
    assert len(set(seen)) == 2
    single = min(int(r["durationMs"]) for r in results) / 1000  # type: ignore[call-overload]
    assert elapsed < single * 1.8


def test_a_missing_target_is_rejected() -> None:
    result = sandbox.run(request(target="no/such/dir", data=archive(PROJECT)))
    assert result["status"] == "rejected" and "does not exist" in result["limitations"][0]


@pytest.mark.parametrize("runner", ["pytest", "jest"])
def test_a_target_that_leads_out_of_the_work_folder_is_rejected(monkeypatch: pytest.MonkeyPatch, tmp_path: Path, runner: str) -> None:
    # extract() refuses links, so plant one behind its back: the target check must hold on its own.
    outside = tmp_path / "outside"
    outside.mkdir()

    def plant_link(data: bytes, dest: Path) -> int:
        try:
            (dest / "out").symlink_to(outside, target_is_directory=True)
        except OSError:
            pytest.skip("this user may not create symbolic links")
        return 0

    monkeypatch.setattr(sandbox, "missing_tool", lambda _: None)  # Node may not be installed here
    monkeypatch.setattr(sandbox, "extract", plant_link)
    monkeypatch.setattr(sandbox, "execute", lambda *_: pytest.fail("the run must not start"))
    result = sandbox.run(request(runner=runner, target="out"))
    assert result["status"] == "rejected" and "outside the repository" in result["limitations"][0]


@pytest.mark.parametrize("target", ["", "tests", "tests/", "./tests", "tests/a b.py"])
def test_a_target_inside_the_work_folder_reaches_the_runner_unchanged(monkeypatch: pytest.MonkeyPatch, target: str) -> None:
    seen: list[str] = []

    def record(runner: object, ctx: sandbox.Context) -> tuple[int, bool, str, list[str]]:
        seen.append(ctx.target)
        return 0, False, "1 passed in 0.01s", []

    monkeypatch.setattr(sandbox, "execute", record)
    sandbox.run(request(target=target, data=archive({"tests/a b.py": "x"})))
    assert seen == [target]


def test_the_run_time_limit_starts_after_waiting_for_a_slot(monkeypatch: pytest.MonkeyPatch) -> None:
    import threading

    lock = threading.BoundedSemaphore(1)
    monkeypatch.setattr(sandbox, "_LOCK", lock)
    monkeypatch.setattr(sandbox, "RUN_TIMEOUT_SECONDS", 3)
    lock.acquire()
    threading.Timer(2.0, lock.release).start()  # another run holds the only slot for 2 s
    slow = {"tests/test_slow.py": "import time\n\ndef test_slow():\n    time.sleep(1.5)\n"}
    result = sandbox.run(request(data=archive(slow)))
    assert result["status"] == "passed", result["limitations"]


def test_a_target_that_is_a_file_is_rejected_for_runners_that_run_in_a_folder(monkeypatch: pytest.MonkeyPatch) -> None:
    monkeypatch.setattr(sandbox, "missing_tool", lambda _: None)  # Node may not be installed here
    result = sandbox.run(request(runner="jest", target="package.json", data=archive({"package.json": "{}"})))
    assert result["status"] == "rejected" and "folder" in result["limitations"][0]


def test_long_output_keeps_its_end_where_summaries_are(monkeypatch: pytest.MonkeyPatch) -> None:
    import os

    monkeypatch.setattr(sandbox, "MAX_OUTPUT_BYTES", 200_000)
    code = "for _ in range(4000): print('y' * 99)\nprint('THE-END')\n"
    _, _, output = sandbox.run_process([sys.executable, "-c", code], Path.cwd(), dict(os.environ), 60)
    assert output.rstrip().endswith("THE-END")
    assert "[output truncated" in output
