"""
Deployment source interface: CI/CD runs (deployments and pipelines) of a project for a time window, read from GitHub
Actions, GitLab CI, Azure Pipelines or Jenkins. Adapters only read; a source that cannot be read raises
SourceUnavailable (from logsources.base) with a message safe to show.
"""

from __future__ import annotations

from dataclasses import dataclass
from datetime import datetime
from typing import Protocol

STATUSES = ("succeeded", "failed", "cancelled", "running", "other")


@dataclass(frozen=True)
class DeploymentRun:
    provider: str  # display name: "GitHub Actions", "GitLab CI", "Azure Pipelines", "Jenkins"
    pipeline: str
    run_id: str
    status: str  # one of STATUSES
    commit: str | None
    branch: str | None
    started_at: datetime | None
    finished_at: datetime | None
    url: str | None
    # "pipelines": the run's pipeline is listed as a deployment. "default_branch": no list was given, so any run on the
    # default branch counts; it is not confirmed to be a deployment.
    matched_by: str = "pipelines"

    @property
    def at(self) -> datetime | None:
        """When the run ended, or started while it is still running."""
        return self.finished_at or self.started_at


class DeploymentSource(Protocol):
    name: str
    truncated: bool  # set by runs(): the source may hold more runs in the window than were read

    def runs(self, start: datetime, end: datetime, limit: int) -> list[DeploymentRun]: ...


def matches(pipeline: str, file_name: str | None, branch: str | None, pipelines: list[str], default_branch: str) -> bool:
    """A run counts when its name (or workflow file) is listed, or, with no list, when it ran on the default branch."""
    if pipelines:
        wanted = {p.lower() for p in pipelines}
        return pipeline.lower() in wanted or (file_name or "").lower() in wanted
    return (branch or "").removeprefix("refs/heads/") == default_branch
