"""Jenkins builds: `GET {base}/job/{folder}/job/{name}/api/json?tree=builds[...]` for each listed job."""

from __future__ import annotations

from datetime import UTC, datetime, timedelta
from typing import Any
from urllib.parse import quote

import httpx
from pydantic import SecretStr

from hauntops_worker.deployments.base import DeploymentRun
from hauntops_worker.logsources.base import SourceUnavailable, as_dict, as_list, auth_headers, clean, client, send

NAME = "Jenkins"
_RESULT = {"SUCCESS": "succeeded", "FAILURE": "failed", "UNSTABLE": "failed", "ABORTED": "cancelled", "NOT_BUILT": "cancelled"}
_TREE = "builds[number,result,building,timestamp,duration,url,actions[lastBuiltRevision[SHA1,branch[name]]]]{0,50}"


def job_path(job: str) -> str:
    return "".join(f"/job/{quote(part, safe='')}" for part in job.split("/"))


class JenkinsSource:
    name = "jenkins"

    def __init__(self, config: dict[str, Any], secret: SecretStr | None, transport: httpx.BaseTransport | None = None,
                 allow_private: bool = False) -> None:
        self._base = str(config["baseUrl"]).rstrip("/")
        self._auth = str(config.get("auth") or "none")
        self._jobs = [str(j) for j in config.get("jobs") or []]
        self._secret = secret
        self._http = client(self._base, allow_private, transport)
        self.truncated = False

    def runs(self, start: datetime, end: datetime, limit: int) -> list[DeploymentRun]:
        runs: list[DeploymentRun] = []
        for job in self._jobs:
            request = self._http.build_request("GET", f"{self._base}{job_path(job)}/api/json", params={"tree": _TREE},
                                               headers={"Accept": "application/json", **auth_headers(self._auth, self._secret)})
            data = send(self._http, NAME, request)
            if not isinstance(data, dict) or not isinstance(data.get("builds"), list):
                raise SourceUnavailable(f"{NAME} did not return builds for {job}.")
            for item in as_list(data.get("builds")):
                run = self._run(job, as_dict(item))
                if run is not None and run.started_at is not None and start <= run.started_at <= end:
                    runs.append(run)
        # Newest first before cutting, so the builds nearest the incident are the ones kept.
        runs.sort(key=lambda r: r.started_at or start, reverse=True)
        self.truncated = len(runs) > limit
        return sorted(runs[:limit], key=lambda r: r.started_at or start)

    def _run(self, job: str, b: dict[str, Any]) -> DeploymentRun | None:
        try:
            started = datetime.fromtimestamp(float(b["timestamp"]) / 1000, tz=UTC)
            duration = timedelta(milliseconds=float(b.get("duration") or 0))
        except (KeyError, TypeError, ValueError, OverflowError, OSError):
            return None
        revision: dict[str, Any] = {}
        for action in as_list(b.get("actions")):
            if isinstance(action, dict) and isinstance(action.get("lastBuiltRevision"), dict):
                revision = action["lastBuiltRevision"]
                break
        branches = [as_dict(x).get("name") for x in as_list(revision.get("branch"))]
        building = b.get("building") is True
        return DeploymentRun(
            provider=NAME, pipeline=job, run_id=clean(str(b.get("number"))),
            status="running" if building else _RESULT.get(str(b.get("result")), "other"),
            commit=revision.get("SHA1") if isinstance(revision.get("SHA1"), str) else None,
            branch=branches[0] if branches and isinstance(branches[0], str) else None,
            started_at=started, finished_at=None if building else started + duration,
            url=b.get("url") if isinstance(b.get("url"), str) else None)
