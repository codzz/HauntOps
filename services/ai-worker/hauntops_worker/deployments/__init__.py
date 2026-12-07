"""CI/CD sources a project has connected on the Integrations page, opened for one investigation."""

from __future__ import annotations

import uuid
from typing import Any

import psycopg
from pydantic import SecretStr

from hauntops_worker.deployments.azure_pipelines import AzurePipelinesSource
from hauntops_worker.deployments.base import DeploymentRun, DeploymentSource
from hauntops_worker.deployments.github_actions import GitHubActionsSource
from hauntops_worker.deployments.gitlab_ci import GitLabCiSource
from hauntops_worker.deployments.jenkins import JenkinsSource
from hauntops_worker.logsources.base import SourceUnavailable
from hauntops_worker.repos.base import RepositoryUnavailable
from hauntops_worker.secrets import SecretUnavailable, unprotect

__all__ = ["DeploymentRun", "DeploymentSource", "open_deployment_sources"]

_KINDS = ("GitHubActions", "GitLabCi", "AzurePipelines", "Jenkins")
_HOST = {"GitHubActions": "GitHub", "GitLabCi": "GitLab", "AzurePipelines": "AzureDevOps"}
LABELS = {"GitHubActions": "GitHub Actions", "GitLabCi": "GitLab CI", "AzurePipelines": "Azure Pipelines", "Jenkins": "Jenkins"}


def open_deployment_sources(conn: psycopg.Connection[Any], project_id: uuid.UUID, key: bytes | None, allow_private: bool,
                            github_api_base: str) -> tuple[list[DeploymentSource], list[str]]:
    """
    The project's connected CI/CD sources, and a note for each one that could not be opened. Host kinds use the token
    saved for the repository host (none means anonymous). Scoped to the one project.
    """
    with conn.transaction(), conn.cursor() as cur:
        cur.execute("SELECT repository_kind, repository_url, default_branch FROM projects WHERE id = %s", (project_id,))
        project = cur.fetchone()
        cur.execute("SELECT id, kind, config, secret_ciphertext FROM integrations WHERE project_id = %s AND kind = ANY(%s) ORDER BY kind",
                    (project_id, [*_KINDS, *_HOST.values()]))
        rows = {r["kind"]: r for r in cur.fetchall()}
    if project is None:
        return [], []

    def secret_of(row: dict[str, Any] | None) -> SecretStr | None:
        if row is None or row["secret_ciphertext"] is None:
            return None
        if key is None:
            raise SecretUnavailable("HAUNTOPS_ENCRYPTION_KEY is not set on the worker, so its credential cannot be read.")
        return SecretStr(unprotect(key, row["secret_ciphertext"], f"integration:{row['id']}:{row['kind']}"))

    sources: list[DeploymentSource] = []
    notes: list[str] = []
    for kind in _KINDS:
        row = rows.get(kind)
        if row is None:
            continue
        config = dict(row["config"] or {})
        pipelines = [str(p) for p in config.get("pipelines") or [] if isinstance(p, str)]
        branch = str(project["default_branch"] or "main")
        url = str(project["repository_url"] or "")
        try:
            if kind == "Jenkins":
                sources.append(JenkinsSource(config, secret_of(row), allow_private=allow_private))
            elif kind == "GitHubActions" and project["repository_kind"] in ("GitHub", "GitHubEnterprise"):
                from hauntops_worker.repos.github import parse_repository_url

                enterprise = project["repository_kind"] == "GitHubEnterprise"
                owner, repo = parse_repository_url(url, enterprise)
                host_config = dict((rows.get("GitHub") or {}).get("config") or {})
                api = str(host_config.get("apiBase") or "") or (f"https://{url.split('/')[2]}/api/v3" if enterprise else github_api_base)
                sources.append(GitHubActionsSource(api, owner, repo, secret_of(rows.get("GitHub")), pipelines, branch,
                                                   enterprise=enterprise, allow_private=allow_private))
            elif kind == "GitLabCi" and project["repository_kind"] == "GitLab":
                from hauntops_worker.repos.gitlab import parse_gitlab_url

                base, path = parse_gitlab_url(url)
                host = rows.get("GitLab")
                saved_for = str(dict((host or {}).get("config") or {}).get("baseUrl") or "")
                # A token is never sent to a server other than the one it was saved for.
                token = secret_of(host) if not saved_for or saved_for.rstrip("/").lower() == base else None
                sources.append(GitLabCiSource(base, path, token, pipelines, branch, allow_private=allow_private))
            elif kind == "AzurePipelines" and project["repository_kind"] == "AzureDevOps":
                from hauntops_worker.repos.azure_devops import parse_azure_url

                org, azure_project, _ = parse_azure_url(url)
                sources.append(AzurePipelinesSource(org, azure_project, secret_of(rows.get("AzureDevOps")), pipelines, branch))
            else:
                notes.append(f"{LABELS[kind]} was not read: the project's repository is no longer on that host.")
        except (SecretUnavailable, SourceUnavailable, RepositoryUnavailable) as ex:
            notes.append(f"{LABELS[kind]} was not read: {ex}")
        except (KeyError, TypeError, ValueError, IndexError):
            notes.append(f"{LABELS[kind]} was not read: its saved settings are incomplete. Save them again on the Integrations page.")
    return sources, notes
