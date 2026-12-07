"""GitHub Actions workflow runs: `GET /repos/{owner}/{repo}/actions/runs?created=start..end`."""

from __future__ import annotations

from datetime import datetime

import httpx
from pydantic import SecretStr

from hauntops_worker.deployments.base import DeploymentRun, matches
from hauntops_worker.logsources.base import SourceUnavailable, as_dict, as_list, clean, client, parse_time, send

NAME = "GitHub Actions"
_STATUS = {"success": "succeeded", "failure": "failed", "timed_out": "failed", "startup_failure": "failed", "cancelled": "cancelled"}


class GitHubActionsSource:
    name = "github-actions"

    def __init__(self, api_base: str, owner: str, repo: str, token: SecretStr | None, pipelines: list[str], default_branch: str, *,
                 enterprise: bool = False, allow_private: bool = False, transport: httpx.BaseTransport | None = None) -> None:
        self._api = api_base.rstrip("/")
        self._path = f"/repos/{owner}/{repo}/actions/runs"
        self._token = token
        self._pipelines = pipelines
        self._default_branch = default_branch
        # A GitHub Enterprise server is user-entered, so it is checked; api.github.com is the installation's own setting.
        self._http = client(self._api if enterprise else None, allow_private, transport)
        self.truncated = False

    def runs(self, start: datetime, end: datetime, limit: int) -> list[DeploymentRun]:
        headers = {"Accept": "application/vnd.github+json", "X-GitHub-Api-Version": "2022-11-28"}
        if self._token is not None:
            headers["Authorization"] = f"Bearer {self._token.get_secret_value()}"
        page = min(limit, 100)
        params = {"created": f"{start.isoformat()}..{end.isoformat()}", "per_page": str(page)}
        if not self._pipelines:
            params["branch"] = self._default_branch  # filter on the server, so other branches' runs cannot fill the page
        request = self._http.build_request("GET", self._api + self._path, headers=headers, params=params)
        try:
            data = send(self._http, NAME, request)
        except SourceUnavailable as ex:
            if "HTTP 404" in str(ex) or "HTTP 403" in str(ex):
                raise SourceUnavailable(f"{NAME} history could not be read ({'HTTP 404' if '404' in str(ex) else 'HTTP 403'}): for a private "
                                        "repository, save a GitHub token with Actions: read and Contents: read.") from None
            raise
        runs: list[DeploymentRun] = []
        raw = as_list(as_dict(data).get("workflow_runs"))
        self.truncated = len(raw) >= page
        for item in raw:
            run = as_dict(item)
            name = clean(str(run.get("name") or "workflow"))
            path = str(run.get("path") or "")
            branch = run.get("head_branch") if isinstance(run.get("head_branch"), str) else None
            if not run or not matches(name, path.rsplit("/", 1)[-1] or None, branch, self._pipelines, self._default_branch):
                continue
            completed = run.get("status") == "completed"
            status = _STATUS.get(str(run.get("conclusion")), "other") if completed else "running"
            runs.append(DeploymentRun(
                provider=NAME, pipeline=name, run_id=clean(str(run.get("id"))), status=status,
                commit=run.get("head_sha") if isinstance(run.get("head_sha"), str) else None, branch=branch,
                started_at=parse_time(run.get("run_started_at")), finished_at=parse_time(run.get("updated_at")) if completed else None,
                url=run.get("html_url") if isinstance(run.get("html_url"), str) else None,
                matched_by="pipelines" if self._pipelines else "default_branch"))
        return runs[:limit]
