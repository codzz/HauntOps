"""
Which sandbox runner can execute a repository's tests, derived from discovery's test-framework detections.
The sandbox allowlist (services/sandbox/sandbox.py RUNNERS) must contain every runner named here.
"""

from __future__ import annotations

from dataclasses import dataclass
from pathlib import PurePosixPath

from hauntops_worker.contracts.generated.discovery_result_schema import DiscoveryResult
from hauntops_worker.languages.base import parent_dir

_FRAMEWORK_RUNNERS = {"xUnit": "dotnet-test", "NUnit": "dotnet-test", "MSTest": "dotnet-test", "pytest": "pytest"}


@dataclass(frozen=True)
class RunPlan:
    runner: str
    target: str
    language: str
    reason: str


def plan_runs(result: DiscoveryResult) -> tuple[list[RunPlan], list[str]]:
    """Run plans, one per detected test project, and the frameworks the sandbox cannot run."""
    plans: list[RunPlan] = []
    unsupported: list[str] = []
    seen: set[tuple[str, str]] = set()
    for framework in result.testFrameworks:
        runner = _FRAMEWORK_RUNNERS.get(framework.name)
        if runner is None:
            unsupported.append(framework.name)
            continue
        for source in framework.detectedBy:
            if runner == "dotnet-test":
                target = source.path if source.path.endswith(("proj")) else parent_dir(source.path)
            else:  # pytest runs from the repository root against the folder that holds its configuration
                target = parent_dir(source.path) if PurePosixPath(source.path).name in ("pyproject.toml", "pytest.ini") else ""
            key = (runner, target)
            if key in seen:
                continue
            seen.add(key)
            plans.append(RunPlan(runner=runner, target=target, language=framework.language or "",
                                 reason=f"{framework.name} detected in {source.path} ({source.rule})"))
    return plans, sorted(set(unsupported))
