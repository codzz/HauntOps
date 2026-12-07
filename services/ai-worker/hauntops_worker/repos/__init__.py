"""Repository adapters. open_repository picks one from the project's repository kind and says why when none fits."""

from __future__ import annotations

from collections.abc import Callable
from pathlib import Path
from typing import Any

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
from hauntops_worker.repos.azure_devops import AzureDevOpsRepository
from hauntops_worker.repos.github import GitHubRepository
from hauntops_worker.repos.gitlab import GitLabRepository, parse_gitlab_url
from hauntops_worker.repos.local_git import LocalGitRepository
from hauntops_worker.secrets import IntegrationNotConfigured

__all__ = [
    "AzureDevOpsRepository", "CommitInfo", "Credentials", "GitLabRepository", "IntegrationConfig", "FileEntry", "FileTree", "GitHubRepository", "LocalGitRepository", "RepositoryAdapter",
    "RepositoryUnavailable", "check_path", "check_ref", "open_repository",
]

# Returns the stored credential for an integration kind, or raises an exception whose message says why it cannot.
Credentials = Callable[[str], SecretStr]
# Returns the non-secret settings of an integration kind ({} when there is none).
IntegrationConfig = Callable[[str], dict[str, Any]]

_SUPPORTED = "Supported: GitHub, GitHub Enterprise, GitLab and Azure DevOps, and local repositories set up by the demo profile."


def _token(credentials: Credentials | None, kind: str) -> SecretStr | None:
    """The stored token, or None to read anonymously when none is configured. A token that cannot be read is an error."""
    if credentials is None:
        return None
    try:
        return credentials(kind)
    except IntegrationNotConfigured:
        return None
    except RepositoryUnavailable:
        raise
    except Exception as ex:  # noqa: BLE001 - SecretUnavailable and friends: their messages never contain the secret
        raise RepositoryUnavailable(str(ex)) from None


def open_repository(kind: str, url: str | None, repos_root: Path | None, credentials: Credentials | None = None,
                    github_api_base: str = "https://api.github.com", allow_private: bool = False,
                    integration_config: IntegrationConfig | None = None) -> RepositoryAdapter:
    if kind == "None" or not url:
        raise RepositoryUnavailable("No repository is connected to this project.")
    if kind == "Local":
        if repos_root is None:
            raise RepositoryUnavailable("Local repositories are not configured on this worker (HAUNTOPS_REPOS_ROOT is not set).")
        if not url.startswith("local:"):
            raise RepositoryUnavailable("Local repository reference must look like 'local:<name>'.")
        return LocalGitRepository(repos_root, url.removeprefix("local:"))
    if kind == "GitHub":
        return GitHubRepository(url, _token(credentials, "GitHub"), api_base=github_api_base)
    if kind == "GitHubEnterprise":
        settings = integration_config("GitHub") if integration_config else {}
        api_base = str(settings.get("apiBase") or "") or "https://api.github.com"  # the adapter turns the default into https://{host}/api/v3
        return GitHubRepository(url, _token(credentials, "GitHub"), api_base=api_base, allow_private=allow_private)
    if kind == "GitLab":
        token = _token(credentials, "GitLab")
        saved_for = str((integration_config("GitLab") if integration_config else {}).get("baseUrl") or "")
        # Defence in depth: the API removes a token when the repository moves to another server, but a token is never sent
        # to a server other than the one it was saved for, whatever the database says.
        if token is not None and saved_for and saved_for.rstrip("/").lower() != parse_gitlab_url(url)[0]:
            raise RepositoryUnavailable(f"The stored GitLab token was saved for {saved_for}, not for this repository's server. "
                                        "Save a token for this server on the Integrations page.")
        return GitLabRepository(url, token, allow_private=allow_private)
    if kind == "AzureDevOps":
        return AzureDevOpsRepository(url, _token(credentials, "AzureDevOps"))
    raise RepositoryUnavailable(f"This repository host is not supported. {_SUPPORTED}")
