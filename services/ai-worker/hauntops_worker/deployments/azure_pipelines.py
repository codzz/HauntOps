"""Azure Pipelines builds: `GET https://dev.azure.com/{org}/{project}/_apis/build/builds?minTime&maxTime`."""

from __future__ import annotations

import base64
from datetime import datetime
from urllib.parse import quote

import httpx
from pydantic import SecretStr

from hauntops_worker.deployments.base import DeploymentRun, matches
from hauntops_worker.logsources.base import SourceUnavailable, as_dict, as_list, clean, client, parse_time, send

NAME = "Azure Pipelines"
_RESULT = {"succeeded": "succeeded", "failed": "failed", "partiallySucceeded": "failed", "canceled": "cancelled"}


class AzurePipelinesSource:
    name = "azure-pipelines"

    def __init__(self, organization: str, project: str, token: SecretStr | None, pipelines: list[str], default_branch: str, *,
                 transport: httpx.BaseTransport | None = None) -> None:
        self._url = f"https://dev.azure.com/{quote(organization, safe='')}/{quote(project, safe='')}/_apis/build/builds"
        self._token = token
        self._pipelines = pipelines
        self._default_branch = default_branch
        self._http = client(None, False, transport)  # a fixed Microsoft host
        self.truncated = False

    def runs(self, start: datetime, end: datetime, limit: int) -> list[DeploymentRun]:
        headers = {"Accept": "application/json"}
        if self._token is not None:
            headers["Authorization"] = "Basic " + base64.b64encode(f":{self._token.get_secret_value()}".encode()).decode("ascii")
        page = min(limit, 100)
        params = {"minTime": start.isoformat(), "maxTime": end.isoformat(), "$top": str(page), "queryOrder": "finishTimeDescending",
                  "api-version": "7.1"}
        if not self._pipelines:
            params["branchName"] = f"refs/heads/{self._default_branch}"
        request = self._http.build_request("GET", self._url, headers=headers, params=params)
        data = send(self._http, NAME, request)
        if not isinstance(data, dict):
            raise SourceUnavailable(f"{NAME} did not return a list of builds (a sign-in page, perhaps: check the token's Build (Read)).")
        runs: list[DeploymentRun] = []
        raw = as_list(data.get("value"))
        self.truncated = len(raw) >= page
        for item in raw:
            b = as_dict(item)
            name = clean(str(as_dict(b.get("definition")).get("name") or "pipeline"))
            branch = b.get("sourceBranch") if isinstance(b.get("sourceBranch"), str) else None
            if not b or not matches(name, None, branch, self._pipelines, self._default_branch):
                continue
            finished = b.get("status") == "completed"
            url = as_dict(as_dict(b.get("_links")).get("web")).get("href")
            runs.append(DeploymentRun(
                provider=NAME, pipeline=name, run_id=clean(str(b.get("id"))),
                status=_RESULT.get(str(b.get("result")), "other") if finished else "running",
                commit=b.get("sourceVersion") if isinstance(b.get("sourceVersion"), str) else None,
                branch=branch.removeprefix("refs/heads/") if branch else None,
                started_at=parse_time(b.get("startTime")), finished_at=parse_time(b.get("finishTime")) if finished else None,
                url=url if isinstance(url, str) else None, matched_by="pipelines" if self._pipelines else "default_branch"))
        return runs[:limit]
