"""
Detector interface for project discovery. Each ecosystem (build system plus language) is one detector module.
Detectors only report what a named file shows, and every detection records the file and rule that produced it.
"""

from __future__ import annotations

from collections.abc import Callable
from dataclasses import dataclass, field
from pathlib import PurePosixPath
from typing import Protocol

from hauntops_worker.contracts.generated.discovery_result_schema import (
    DependencyManifest,
    DetectedByItem,
    Detection,
    Module,
)
from hauntops_worker.repos import FileEntry

# Directories that hold generated or third-party files, even when someone commits them.
IGNORED_DIRS = frozenset({
    ".git", "node_modules", "bin", "obj", "dist", "build", "out", "target", ".venv", "venv", "__pycache__",
    "vendor", ".next", ".tox", ".mypy_cache", ".pytest_cache", "coverage",
})


def is_ignored(path: str) -> bool:
    return any(part in IGNORED_DIRS for part in PurePosixPath(path).parts[:-1])


@dataclass
class RepoView:
    """The files of one commit, with a size-capped reader. Detectors never touch git directly."""

    files: tuple[FileEntry, ...]
    read: Callable[[str], str | None]

    def named(self, *names: str) -> list[str]:
        wanted = {n.lower() for n in names}
        return [f.path for f in self.files if PurePosixPath(f.path).name.lower() in wanted and not is_ignored(f.path)]

    def with_suffix(self, *suffixes: str) -> list[str]:
        wanted = tuple(s.lower() for s in suffixes)
        return [f.path for f in self.files if f.path.lower().endswith(wanted) and not is_ignored(f.path)]


@dataclass
class Findings:
    frameworks: list[Detection] = field(default_factory=list)
    build_tools: list[Detection] = field(default_factory=list)
    test_frameworks: list[Detection] = field(default_factory=list)
    manifests: list[DependencyManifest] = field(default_factory=list)
    entry_points: list[Detection] = field(default_factory=list)
    modules: list[Module] = field(default_factory=list)
    limitations: list[str] = field(default_factory=list)


class Detector(Protocol):
    name: str

    def detect(self, view: RepoView) -> Findings: ...


def detection(name: str, language: str | None, path: str, rule: str) -> Detection:
    return Detection(name=name, language=language, detectedBy=[DetectedByItem(path=path, rule=rule)])


def parent_dir(path: str) -> str:
    parent = str(PurePosixPath(path).parent)
    return "" if parent == "." else parent
