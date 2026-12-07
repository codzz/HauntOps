"""GitLab CI pipelines: `GET /api/v4/projects/:id/pipelines?updated_after&updated_before`."""

from __future__ import annotations

from datetime import datetime
from urllib.parse import quote

import httpx
from pydantic import SecretStr

from hauntops_worker.deployments.base import DeploymentRun, matches
from hauntops_worker.logsources.base import as_dict, as_list, clean, client, parse_time, send

NAME = "GitLab CI"
_STATUS = {"success": "succeeded", "failed": "failed", "canceled": "cancelled", "canceling": "cancelled", "skipped": "cancelled",
           "running": "running", "pending": "running", "created": "running", "preparing": "running", "waiting_for_resource": "running"}
_FINISHED = {"succeeded", "failed", "cancelled"}
_PUBLIC = "https://gitlab.com"


class GitLabCiSource:
    name = "gitlab-ci"

    def __init__(self, base_url: str, project_path: str, token: SecretStr | None, pipelines: list[str], default_branch: str, *,
                 allow_private: bool = False, transport: httpx.BaseTransport | None = None) -> None:
        self._base = base_url.rstrip("/")
        self._project = f"{self._base}/api/v4/projects/{quote(project_path, safe='')}"
        self._token = token
        self._pipelines = pipelines
        self._default_branch = default_branch
        self._http = client(None if self._base.lower() == _PUBLIC else self._base, allow_private, transport)
        self.truncated = False

    def runs(self, start: datetime, end: datetime, limit: int) -> list[DeploymentRun]:
        headers = {"Accept": "application/json"}
        if self._token is not None:
            headers["PRIVATE-TOKEN"] = self._token.get_secret_value()
        page = min(limit, 100)
        params = {"updated_after": start.isoformat(), "updated_before": end.isoformat(), "per_page": str(page), "order_by": "updated_at"}
        if not self._pipelines:
            params["ref"] = self._default_branch
        request = self._http.build_request("GET", f"{self._project}/pipelines", headers=headers, params=params)
        runs: list[DeploymentRun] = []
        raw = as_list(send(self._http, NAME, request))
        self.truncated = len(raw) >= page
        for item in raw:
            p = as_dict(item)
            ref = p.get("ref") if isinstance(p.get("ref"), str) else None
            name = clean(str(p.get("name") or ref or "pipeline"))
            if not p or not (matches(name, ref, ref, self._pipelines, self._default_branch)):
                continue
            status = _STATUS.get(str(p.get("status")), "other")
            runs.append(DeploymentRun(
                provider=NAME, pipeline=name, run_id=clean(str(p.get("id"))), status=status,
                commit=p.get("sha") if isinstance(p.get("sha"), str) else None, branch=ref,
                started_at=parse_time(p.get("started_at")) or parse_time(p.get("created_at")),
                finished_at=(parse_time(p.get("finished_at")) or parse_time(p.get("updated_at"))) if status in _FINISHED else None,
                url=p.get("web_url") if isinstance(p.get("web_url"), str) else None,
                matched_by="pipelines" if self._pipelines else "default_branch"))
        return runs[:limit]
