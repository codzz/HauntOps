"""Grafana Loki: one `query_range` call per investigation (LogQL, oldest first, at most `limit` records)."""

from __future__ import annotations

import json
from datetime import UTC, datetime
from typing import Any

import httpx
from pydantic import SecretStr

from hauntops_worker.logsources.base import (PulledRecord, PullResult, SourceUnavailable, as_dict, as_list, auth_headers, client, level_of,
                                              record_id, send)
from hauntops_worker.logsources.query import regex_alternation, render

NAME = "Loki"
_MESSAGE_KEYS = ("msg", "message", "Message")
_LEVEL_KEYS = ("level", "severity", "lvl", "detected_level")
_REQUEST_KEYS = ("request_id", "requestId", "trace_id", "traceId")
_SERVICE_FALLBACKS = ("service_name", "service", "app", "job", "container")


class LokiSource:
    name = "loki"

    def __init__(self, config: dict[str, Any], secret: SecretStr | None, transport: httpx.BaseTransport | None = None,
                 allow_private: bool = False) -> None:
        self._base = str(config["baseUrl"]).rstrip("/")
        self._auth = str(config.get("auth") or "none")
        self._query = str(config.get("query") or '{service_name=~"{services}"}')
        self._service_label = str(config.get("serviceLabel") or "service_name")
        self._level_label = str(config.get("levelLabel") or "level")
        self._secret = secret
        self._http = client(self._base, allow_private, transport)

    def pull(self, start: datetime, end: datetime, services: list[str], limit: int) -> PullResult:
        query = render(self._query, regex_alternation(services))
        # Exactly `limit`: Loki refuses more than max_entries_limit_per_query (5000 by default). A full answer may be cut.
        params = {"query": query, "start": _ns(start), "end": _ns(end), "limit": str(limit), "direction": "forward"}
        request = self._http.build_request("GET", f"{self._base}/loki/api/v1/query_range", params=params,
                                           headers={"Accept": "application/json", **auth_headers(self._auth, self._secret)})
        data = send(self._http, NAME, request)
        result = as_dict(as_dict(data).get("data")).get("result")
        if as_dict(data).get("status") != "success" or not isinstance(result, list):
            raise SourceUnavailable(f"{NAME} did not return log streams for the query.")
        records = [r for stream in result if isinstance(stream, dict) for r in self._records(stream)]
        records.sort(key=lambda r: (r.logged_at, r.source_record_id))
        return PullResult(self.name, records[:limit], len(records) >= limit)

    def _records(self, stream: dict[str, Any]) -> list[PulledRecord]:
        labels = {str(k): str(v) for k, v in as_dict(stream.get("stream")).items()}
        label_key = json.dumps(labels, sort_keys=True)
        out: list[PulledRecord] = []
        for value in as_list(stream.get("values")):
            if not isinstance(value, list) or len(value) < 2:
                continue
            try:
                at = datetime.fromtimestamp(int(value[0]) / 1_000_000_000, tz=UTC)
            except (TypeError, ValueError, OverflowError, OSError):
                continue
            line = str(value[1])
            parsed = _json_object(line)
            message = next((str(parsed[k]) for k in _MESSAGE_KEYS if k in parsed), line)
            level = labels.get(self._level_label) or next((parsed[k] for k in _LEVEL_KEYS if k in parsed), None)
            service = labels.get(self._service_label) or next((labels[k] for k in _SERVICE_FALLBACKS if k in labels), "unknown")
            request_id = next((str(parsed[k]) for k in _REQUEST_KEYS if k in parsed), None)
            out.append(PulledRecord(logged_at=at, level=level_of(level), service=service, message=message, request_id=request_id,
                                    source_record_id=record_id(str(value[0]), label_key, line)))
        return out


def _ns(dt: datetime) -> str:
    return str(int(dt.timestamp() * 1_000_000_000))


def _json_object(line: str) -> dict[str, Any]:
    if not line.startswith("{"):
        return {}
    try:
        parsed = json.loads(line)
    except ValueError:
        return {}
    return parsed if isinstance(parsed, dict) else {}
