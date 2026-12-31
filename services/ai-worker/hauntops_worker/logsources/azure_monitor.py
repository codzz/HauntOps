"""
Azure Monitor Logs (a Log Analytics workspace): signs in with the app registration's client secret, then runs the
owner's KQL query for the window. The query must return the columns timestamp, level, service and message (requestId
is optional); HauntOps adds the time range and a row limit.
"""

from __future__ import annotations

from datetime import datetime
from typing import Any

import httpx
from pydantic import SecretStr

from hauntops_worker.logsources.base import (
    PulledRecord,
    PullResult,
    SourceUnavailable,
    client,
    level_of,
    parse_time,
    record_id,
    send,
)
from hauntops_worker.logsources.query import kql_list, render

NAME = "Azure Monitor"
LOGIN = "https://login.microsoftonline.com"
LOG_ANALYTICS = "https://api.loganalytics.io"
_REQUIRED = ("timestamp", "level", "service", "message")


class AzureMonitorSource:
    name = "azure-monitor"

    def __init__(self, config: dict[str, Any], secret: SecretStr | None, transport: httpx.BaseTransport | None = None,
                 allow_private: bool = False) -> None:
        if secret is None:
            raise SourceUnavailable("Azure Monitor has no client secret. Save one on the Integrations page.")
        self._tenant = str(config["tenantId"])
        self._client_id = str(config["clientId"])
        self._workspace = str(config["workspaceId"])
        self._query = str(config["query"])
        self._secret = secret
        # Fixed Microsoft hosts: nothing user-entered is contacted, so there is no address to check.
        self._http = client(None, allow_private, transport)

    def _token(self) -> str:
        request = self._http.build_request("POST", f"{LOGIN}/{self._tenant}/oauth2/v2.0/token", data={
            "grant_type": "client_credentials", "client_id": self._client_id, "client_secret": self._secret.get_secret_value(),
            "scope": f"{LOG_ANALYTICS}/.default"})
        try:
            data = send(self._http, "Microsoft Entra ID", request)
        except SourceUnavailable as ex:
            raise SourceUnavailable(f"Azure Monitor sign-in failed: {ex}") from None
        token = data.get("access_token") if isinstance(data, dict) else None
        if not isinstance(token, str) or not token:
            raise SourceUnavailable("Azure Monitor sign-in returned no token.")
        return token

    def pull(self, start: datetime, end: datetime, services: list[str], limit: int) -> PullResult:
        query = f"{render(self._query, kql_list(services))}\n| take {limit + 1}"
        request = self._http.build_request("POST", f"{LOG_ANALYTICS}/v1/workspaces/{self._workspace}/query",
                                           json={"query": query, "timespan": f"{start.isoformat()}/{end.isoformat()}"},
                                           headers={"Authorization": f"Bearer {self._token()}", "Accept": "application/json"})
        data = send(self._http, NAME, request)
        tables = data.get("tables") if isinstance(data, dict) else None
        if not isinstance(tables, list) or not tables or not isinstance(tables[0], dict):
            raise SourceUnavailable(f"{NAME} returned no result table for the query.")
        columns = [str(c.get("name")) for c in tables[0].get("columns") or [] if isinstance(c, dict)]
        if not all(c in columns for c in _REQUIRED):
            raise SourceUnavailable(f"{NAME}'s query must return the columns timestamp, level, service and message "
                                    f"(it returned: {', '.join(columns[:10]) or 'none'}).")
        index = {name: columns.index(name) for name in (*_REQUIRED, "requestId") if name in columns}
        records: list[PulledRecord] = []
        for row in tables[0].get("rows") or []:
            if not isinstance(row, list) or len(row) < len(columns):
                continue
            at = parse_time(row[index["timestamp"]])
            if at is None:
                continue
            request_id = row[index["requestId"]] if "requestId" in index else None
            message = str(row[index["message"]] or "")
            service = str(row[index["service"]] or "unknown")
            records.append(PulledRecord(logged_at=at, level=level_of(row[index["level"]]), service=service, message=message,
                                        request_id=str(request_id) if request_id else None,
                                        source_record_id=record_id(at.isoformat(), service, str(request_id or ""), message)))
        records.sort(key=lambda r: (r.logged_at, r.source_record_id))
        return PullResult(self.name, records[:limit], len(records) > limit)
