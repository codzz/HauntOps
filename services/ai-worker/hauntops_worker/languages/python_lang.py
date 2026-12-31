"""Python detector: pyproject.toml, requirements files and setup scripts."""

from __future__ import annotations

import re
import tomllib
from pathlib import PurePosixPath
from typing import Any

from hauntops_worker.contracts.generated.discovery_result_schema import DependencyManifest, Module
from hauntops_worker.languages.base import Findings, RepoView, detection, parent_dir

_LANG = "Python"
_MANIFESTS = ("pyproject.toml", "setup.py", "setup.cfg", "Pipfile", "Pipfile.lock", "poetry.lock", "uv.lock")
_BACKENDS = {
    "hatchling": "Hatch", "setuptools": "setuptools", "poetry": "Poetry", "uv_build": "uv", "flit_core": "Flit",
    "pdm": "PDM", "maturin": "maturin",
}
_FRAMEWORKS = {
    "django": "Django", "flask": "Flask", "fastapi": "FastAPI", "starlette": "Starlette", "aiohttp": "aiohttp",
    "celery": "Celery", "sqlalchemy": "SQLAlchemy", "pydantic": "Pydantic", "langgraph": "LangGraph",
}
_TESTS = {"pytest": "pytest", "nose2": "nose2", "hypothesis": "Hypothesis"}
_REQ_NAME = re.compile(r"^\s*([A-Za-z0-9][A-Za-z0-9._-]*)")


def _dep_name(spec: str) -> str | None:
    m = _REQ_NAME.match(spec)
    return m.group(1).lower().replace("_", "-") if m else None


class PythonDetector:
    name = "python"

    def detect(self, view: RepoView) -> Findings:
        found = Findings()
        requirements = [p for p in view.with_suffix(".txt") if PurePosixPath(p).name.lower().startswith("requirements")]
        for path in view.named(*_MANIFESTS) + requirements:
            found.manifests.append(DependencyManifest(path=path, kind=PurePosixPath(path).name))

        seen_frameworks: set[str] = set()
        seen_tests: set[str] = set()

        def deps(names: list[str], path: str, rule: str) -> None:
            for dep in names:
                if dep in _FRAMEWORKS and _FRAMEWORKS[dep] not in seen_frameworks:
                    seen_frameworks.add(_FRAMEWORKS[dep])
                    found.frameworks.append(detection(_FRAMEWORKS[dep], _LANG, path, f"{rule} {dep}"))
                if dep in _TESTS and _TESTS[dep] not in seen_tests:
                    seen_tests.add(_TESTS[dep])
                    found.test_frameworks.append(detection(_TESTS[dep], _LANG, path, f"{rule} {dep}"))

        for path in view.named("pyproject.toml"):
            text = view.read(path)
            if text is None:
                found.limitations.append(f"{path} could not be read, so its dependencies are unknown.")
                continue
            try:
                data: dict[str, Any] = tomllib.loads(text)
            except tomllib.TOMLDecodeError:
                found.limitations.append(f"{path} is not valid TOML, so its dependencies are unknown.")
                continue
            raw_project = data.get("project")
            project = raw_project if isinstance(raw_project, dict) else {}
            name = str(project.get("name") or PurePosixPath(parent_dir(path) or ".").name or "root")

            backend = str((data.get("build-system") or {}).get("build-backend") or "")
            tool = next((v for k, v in _BACKENDS.items() if backend.startswith(k)), None)
            if tool:
                found.build_tools.append(detection(tool, _LANG, path, f"build-backend = {backend}"))
            elif "poetry" in (data.get("tool") or {}):
                tool = "Poetry"
                found.build_tools.append(detection(tool, _LANG, path, "[tool.poetry] table"))
            else:
                tool = "pip"
                found.build_tools.append(detection(tool, _LANG, path, "pyproject.toml without a build backend; installable with pip"))
            found.modules.append(Module(name=name, path=parent_dir(path), language=_LANG, buildTool=tool))

            specs = [s for s in project.get("dependencies") or [] if isinstance(s, str)]
            for group in (project.get("optional-dependencies") or {}).values():
                specs += [s for s in group if isinstance(s, str)]
            for group in (data.get("dependency-groups") or {}).values():
                specs += [s for s in group if isinstance(s, str)]
            deps([d for d in map(_dep_name, specs) if d], path, "dependency")
            if "pytest" in (data.get("tool") or {}) and "pytest" not in seen_tests:
                seen_tests.add("pytest")
                found.test_frameworks.append(detection("pytest", _LANG, path, "[tool.pytest] table"))

            for script, target in (project.get("scripts") or {}).items():
                found.entry_points.append(detection(f"{script} = {target}", _LANG, path, "[project.scripts]"))

        for path in requirements:
            text = view.read(path)
            if text is not None:
                deps([d for d in map(_dep_name, text.splitlines()) if d and not d.startswith("-")], path, "requirement")

        for path in view.named("__main__.py", "manage.py"):
            found.entry_points.append(detection(path, _LANG, path, PurePosixPath(path).name))

        if "pytest" not in seen_tests:
            for path in view.named("conftest.py", "pytest.ini"):
                seen_tests.add("pytest")
                found.test_frameworks.append(detection("pytest", _LANG, path, PurePosixPath(path).name))
                break
        return found
