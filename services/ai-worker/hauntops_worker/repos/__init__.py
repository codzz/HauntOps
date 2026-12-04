"""Repository adapters. open_repository picks one from the project's repository kind and says why when none fits."""

from __future__ import annotations

from pathlib import Path

from hauntops_worker.repos.base import (
    CommitInfo,
    FileEntry,
    FileTree,
    RepositoryAdapter,
    RepositoryUnavailable,
    check_path,
    check_ref,
)
from hauntops_worker.repos.local_git import LocalGitRepository

__all__ = [
    "CommitInfo", "FileEntry", "FileTree", "LocalGitRepository", "RepositoryAdapter", "RepositoryUnavailable",
    "check_path", "check_ref", "open_repository",
]


def open_repository(kind: str, url: str | None, repos_root: Path | None) -> RepositoryAdapter:
    if kind == "None" or not url:
        raise RepositoryUnavailable("No repository is connected to this project.")
    if kind == "Local":
        if repos_root is None:
            raise RepositoryUnavailable("Local repositories are not configured on this worker (HAUNTOPS_REPOS_ROOT is not set).")
        if not url.startswith("local:"):
            raise RepositoryUnavailable("Local repository reference must look like 'local:<name>'.")
        return LocalGitRepository(repos_root, url.removeprefix("local:"))
    if kind == "GitHub":
        raise RepositoryUnavailable("Reading GitHub repositories is not configured: the GitHub integration is not set up on this installation.")
    raise RepositoryUnavailable("This repository host is not supported yet. Supported: GitHub, and local repositories set up by the demo profile.")
