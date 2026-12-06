"""Repository adapters. open_repository picks one from the project's repository kind and says why when none fits."""

from __future__ import annotations

from collections.abc import Callable
from pathlib import Path

from pydantic import SecretStr

from hauntops_worker.repos.base import (
    CommitInfo,
    FileEntry,
    FileTree,
    RepositoryAdapter,
    RepositoryUnavailable,
    check_path,
    check_ref,
)
from hauntops_worker.repos.github import GitHubRepository
from hauntops_worker.repos.local_git import LocalGitRepository
from hauntops_worker.secrets import IntegrationNotConfigured

__all__ = [
    "CommitInfo", "Credentials", "FileEntry", "FileTree", "GitHubRepository", "LocalGitRepository", "RepositoryAdapter",
    "RepositoryUnavailable", "check_path", "check_ref", "open_repository",
]

# Returns the stored credential for an integration kind, or raises an exception whose message says why it cannot.
Credentials = Callable[[str], SecretStr]


def open_repository(kind: str, url: str | None, repos_root: Path | None, credentials: Credentials | None = None,
                    github_api_base: str = "https://api.github.com") -> RepositoryAdapter:
    if kind == "None" or not url:
        raise RepositoryUnavailable("No repository is connected to this project.")
    if kind == "Local":
        if repos_root is None:
            raise RepositoryUnavailable("Local repositories are not configured on this worker (HAUNTOPS_REPOS_ROOT is not set).")
        if not url.startswith("local:"):
            raise RepositoryUnavailable("Local repository reference must look like 'local:<name>'.")
        return LocalGitRepository(repos_root, url.removeprefix("local:"))
    if kind == "GitHub":
        # Without a stored token the repository is read anonymously: public repositories need no setup. A token that is
        # stored but cannot be read is an error, not a reason to fall back.
        token = None
        if credentials is not None:
            try:
                token = credentials("GitHub")
            except IntegrationNotConfigured:
                token = None
            except RepositoryUnavailable:
                raise
            except Exception as ex:  # noqa: BLE001 - SecretUnavailable and friends: their messages never contain the secret
                raise RepositoryUnavailable(str(ex)) from None
        return GitHubRepository(url, token, api_base=github_api_base)
    raise RepositoryUnavailable("This repository host is not supported yet. Supported: GitHub, and local repositories set up by the demo profile.")
