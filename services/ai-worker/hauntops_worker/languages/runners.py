"""
Which sandbox runner can execute a repository's tests, derived from discovery's test-framework detections.
The sandbox allowlist (services/sandbox/sandbox.py RUNNERS) must contain every runner named here.
"""

from __future__ import annotations

from dataclasses import dataclass
from pathlib import PurePosixPath

from hauntops_worker.contracts.generated.discovery_result_schema import DiscoveryResult
from hauntops_worker.languages.base import parent_dir

_DOTNET = {"xUnit", "NUnit", "MSTest"}
_NODE = {"Jest": "jest", "Vitest": "vitest", "Mocha": "mocha"}
_JAVA = {"JUnit", "TestNG"}
_GRADLE_FILES = ("build.gradle", "build.gradle.kts")
_SETTINGS_FILES = ("settings.gradle", "settings.gradle.kts")


@dataclass(frozen=True)
class RunPlan:
    runner: str
    target: str
    language: str
    reason: str


def runner_for(framework: str, source_path: str) -> str | None:
    """The runner for a test framework detected in `source_path`, or None when the sandbox cannot run it."""
    file = PurePosixPath(source_path).name
    if framework in _DOTNET:
        return "dotnet-test"
    if framework == "pytest":
        return "pytest"
    if framework in _NODE and file == "package.json":
        return _NODE[framework]
    if framework == "go test" and file == "go.mod":
        return "go-test"
    if framework in _JAVA and file == "pom.xml":
        return "maven-test"
    if framework in _JAVA and file in _GRADLE_FILES:
        return "gradle-test"
    return None


def _ancestors(directory: str) -> list[str]:
    parts = PurePosixPath(directory).parts if directory else ()
    return ["/".join(parts[:i]) for i in range(len(parts))]  # "" first, the directory itself excluded


def _target(runner: str, source: str, result: DiscoveryResult, java_sources: set[str]) -> str:
    directory = parent_dir(source)
    if runner == "dotnet-test":
        return source if source.endswith("proj") else directory
    if runner == "pytest":  # runs from the repository root against the folder that holds its configuration
        return directory if PurePosixPath(source).name in ("pyproject.toml", "pytest.ini") else ""
    if runner == "maven-test":  # a module inside a multi-module build runs as part of the top-level pom
        return next((a for a in _ancestors(directory) if f"{a}/pom.xml".lstrip("/") in java_sources), directory)
    if runner == "gradle-test":  # Gradle runs from the directory that holds settings.gradle, which includes the modules
        settings = {parent_dir(m.path) for m in result.dependencyManifests if PurePosixPath(m.path).name in _SETTINGS_FILES}
        return next((a for a in [*_ancestors(directory), directory] if a in settings), directory)
    return directory


def plan_runs(result: DiscoveryResult) -> tuple[list[RunPlan], list[str]]:
    """Run plans, one per detected test project, and the frameworks the sandbox cannot run."""
    plans: list[RunPlan] = []
    unsupported: list[str] = []
    seen: set[tuple[str, str]] = set()
    java_sources = {s.path for f in result.testFrameworks if f.name in _JAVA for s in f.detectedBy}
    java_sources |= {m.path for m in result.dependencyManifests if PurePosixPath(m.path).name == "pom.xml"}
    for framework in result.testFrameworks:
        runnable = False
        for source in framework.detectedBy:
            runner = runner_for(framework.name, source.path)
            if runner is None:
                continue
            runnable = True
            target = _target(runner, source.path, result, java_sources)
            key = (runner, target)
            if key in seen:
                continue
            seen.add(key)
            plans.append(RunPlan(runner=runner, target=target, language=framework.language or "",
                                 reason=f"{framework.name} detected in {source.path} ({source.rule})"))
        if not runnable:
            unsupported.append(framework.name)
    return plans, sorted(set(unsupported))
