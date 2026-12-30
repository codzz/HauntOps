"""A runner whose toolchain is not in this image is refused before anything runs, and the result says what to do."""

from __future__ import annotations

import sys
from pathlib import Path

import pytest

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import sandbox  # noqa: E402
from image import IMAGE, RUNNERS_OF  # noqa: E402
from test_sandbox import PROJECT, archive, request  # noqa: E402

LIGHT_TOOLS = {"dotnet"}  # Python runs this server, so it is always there


def only(monkeypatch: pytest.MonkeyPatch, *tools: str) -> None:
    monkeypatch.setattr(sandbox.shutil, "which", lambda name, **_: f"/usr/bin/{name}" if name in tools else None)


@pytest.mark.parametrize(("runner", "language"), [
    ("jest", "Node"), ("vitest", "Node"), ("mocha", "Node"), ("go-test", "Go"), ("maven-test", "Java"), ("gradle-test", "Java"),
])
def test_a_runner_whose_tool_is_not_in_the_image_is_refused_at_once(monkeypatch: pytest.MonkeyPatch, runner: str, language: str) -> None:
    only(monkeypatch, *LIGHT_TOOLS)
    monkeypatch.setattr(sandbox, "extract", lambda *_: pytest.fail("nothing may be unpacked"))
    monkeypatch.setattr(sandbox, "_LOCK", None)  # and it must not wait for a free slot
    result = sandbox.run(request(runner=runner))
    assert result["status"] == "rejected"
    assert result["limitations"] == [
        f"This sandbox has no {language}. Tests for {language} projects need the full sandbox: see docs/sandbox.md."]
    assert result["exitCode"] is None and result["tests"] is None and result["failedTests"] == []


def test_every_tool_a_runner_needs_must_be_there(monkeypatch: pytest.MonkeyPatch) -> None:
    only(monkeypatch, "java")
    assert "has no Java" in sandbox.run(request(runner="maven-test"))["limitations"][0]
    only(monkeypatch, "java", "mvn")
    assert sandbox.available_runners() == ["maven-test", "pytest"]


def test_dotnet_is_named_when_it_is_missing(monkeypatch: pytest.MonkeyPatch) -> None:
    only(monkeypatch)
    assert sandbox.run(request(runner="dotnet-test"))["limitations"][0].startswith("This sandbox has no .NET. ")


def test_python_tests_run_without_the_other_toolchains(monkeypatch: pytest.MonkeyPatch) -> None:
    only(monkeypatch)
    assert sandbox.run(request(data=archive(PROJECT)))["status"] == "passed"


def test_an_unknown_runner_is_still_not_allowlisted(monkeypatch: pytest.MonkeyPatch) -> None:
    only(monkeypatch)
    assert "not allowlisted" in sandbox.run(request(runner="bash"))["limitations"][0]


@pytest.mark.skipif(IMAGE not in RUNNERS_OF, reason="needs a sandbox image")
def test_the_image_has_exactly_the_toolchains_it_should() -> None:
    assert sandbox.available_runners() == RUNNERS_OF[IMAGE]
