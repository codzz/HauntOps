"""
Offline dependency steps. The sandbox has no network, so a repository's dependencies can come only from what the
image pre-cached at build time (docs/sandbox.md lists the sets). Anything missing is named in a limitation; it never
fails the run silently.
"""

from __future__ import annotations

import re
import tomllib
from collections.abc import Callable
from pathlib import Path, PurePosixPath

MAX_SPECS = 200
TEST_GROUPS = ("test", "tests", "testing", "dev")
_NAME = re.compile(r"^\s*([A-Za-z0-9][A-Za-z0-9._-]*)")


def _name(spec: str) -> str | None:
    m = _NAME.match(spec)
    return m.group(1).lower().replace("_", "-") if m else None


def _constraint(spec: str) -> str:
    rest = spec[len(_NAME.match(spec).group(0)):] if _NAME.match(spec) else ""  # type: ignore[union-attr]
    rest = re.sub(r"^\[[^\]]*\]", "", rest.strip())
    return rest.split(";", 1)[0].strip()


def _requirement_lines(text: str) -> list[str]:
    specs = []
    for raw in text.splitlines():
        line = raw.split(" #", 1)[0].strip()
        if not line or line.startswith(("#", "-")) or "://" in line:
            continue
        specs.append(line)
    return specs


def _pyproject_specs(path: Path, notes: list[str]) -> list[str]:
    try:
        data = tomllib.loads(path.read_text(encoding="utf-8"))
    except (OSError, UnicodeDecodeError, tomllib.TOMLDecodeError) as ex:
        notes.append(f"{path.name} could not be read ({type(ex).__name__}), so its dependencies were not installed.")
        return []
    project = data.get("project") if isinstance(data.get("project"), dict) else {}
    specs = [s for s in project.get("dependencies") or [] if isinstance(s, str)]
    for table in (project.get("optional-dependencies"), data.get("dependency-groups")):
        if isinstance(table, dict):
            for group in TEST_GROUPS:
                specs += [s for s in table.get(group) or [] if isinstance(s, str)]
    return specs


def python_specs(workdir: Path, target: str, notes: list[str] | None = None) -> list[str]:
    """Dependency specs from requirements*.txt and pyproject.toml at the repository root and in the target directory."""
    notes = notes if notes is not None else []
    dirs = [workdir]
    if target and (workdir / target).is_dir() and PurePosixPath(target).parts:
        dirs.append(workdir / target)
    specs: list[str] = []
    for directory in dirs:
        for req in sorted(directory.glob("requirements*.txt")):
            try:
                specs += _requirement_lines(req.read_text(encoding="utf-8"))
            except (OSError, UnicodeDecodeError):
                notes.append(f"{req.name} could not be read, so its dependencies were not installed.")
        if (directory / "pyproject.toml").is_file():
            specs += _pyproject_specs(directory / "pyproject.toml", notes)
    seen: set[str] = set()
    unique: list[str] = []
    for spec in specs:
        name = _name(spec)
        if name and name not in seen:
            seen.add(name)
            unique.append(spec)
    if len(unique) > MAX_SPECS:
        notes.append(f"{len(unique)} Python dependencies are listed; only the first {MAX_SPECS} were installed.")
    return unique[:MAX_SPECS]


def install_python(specs: list[str], pip: Callable[[list[str]], bool]) -> list[str]:
    """
    Install specs with `pip` (which installs from the offline wheelhouse and returns success). On failure each spec is
    tried alone, then by bare name, so one missing package does not leave the rest out. Returns limitations.
    """
    if not specs or pip(specs):
        return []
    installed: list[str] = []
    substituted: list[str] = []
    missing: list[str] = []
    for spec in specs:
        name = _name(spec) or spec
        if pip([spec]):
            installed.append(name)
        elif _constraint(spec) and pip([name]):
            installed.append(name)
            substituted.append(f"{name} (pinned {_constraint(spec)})")
        else:
            missing.append(name)
    parts = [f"Installed {len(installed)} of {len(specs)} Python dependencies from the sandbox's offline package set"]
    if substituted:
        parts.append("the offline version differs from the requested one for: " + ", ".join(substituted))
    if missing:
        parts.append("not available offline: " + ", ".join(missing))
    return ["; ".join(parts) + ". Tests that need the missing packages may fail to import."]
