"""Elastic (Elasticsearch or OpenSearch-compatible `_search`): one search per investigation, oldest first."""

from __future__ import annotations

from datetime import datetime
from typing import Any

import httpx
from pydantic import SecretStr

from hauntops_worker.logsources.base import (PulledRecord, PullResult, SourceUnavailable, as_dict, auth_headers, client, level_of, parse_time,
                                              record_id, send)

NAME = "Elastic"
DEFAULT_FIELDS = {"timestamp": "@timestamp", "message": "message", "level": "log.level", "service": "service.name", "requestId": "trace.id"}
MAX_SIZE = 10_000  # Elasticsearch's default index.max_result_window


class ElasticSource:
    name = "elastic"

    def __init__(self, config: dict[str, Any], secret: SecretStr | None, transport: httpx.BaseTransport | None = None,
                 allow_private: bool = False) -> None:
        self._base = str(config["baseUrl"]).rstrip("/")
        self._auth = str(config.get("auth") or "none")
        self._index = str(config.get("index") or "logs-*")
        self._fields = {**DEFAULT_FIELDS, **{k: v for k, v in (config.get("fields") or {}).items() if isinstance(v, str) and v}}
        self._secret = secret
        self._http = client(self._base, allow_private, transport)

    def pull(self, start: datetime, end: datetime, services: list[str], limit: int) -> PullResult:
        f = self._fields
        filters: list[dict[str, Any]] = [{"range": {f["timestamp"]: {"gte": start.isoformat(), "lte": end.isoformat()}}}]
        if services:
            filters.append({"terms": {f["service"]: services}})
        body = {"size": min(limit + 1, MAX_SIZE), "sort": [{f["timestamp"]: "asc"}], "query": {"bool": {"filter": filters}},
                "_source": [v for v in f.values() if v]}
        request = self._http.build_request("POST", f"{self._base}/{self._index}/_search", json=body,
                                           headers={"Accept": "application/json", **auth_headers(self._auth, self._secret)})
        data = send(self._http, NAME, request)
        hits = as_dict(as_dict(data).get("hits")).get("hits")
        if not isinstance(hits, list):
            raise SourceUnavailable(f"{NAME} did not return search hits for index {self._index}.")
        records: list[PulledRecord] = []
        skipped = 0
        for hit in hits:
            source = hit.get("_source") if isinstance(hit, dict) else None
            at = parse_time(_field(source, f["timestamp"])) if isinstance(source, dict) else None
            if at is None:
                skipped += 1
                continue
            request_id = _field(source, f["requestId"]) if f.get("requestId") else None
            records.append(PulledRecord(
                logged_at=at, level=level_of(_field(source, f["level"])), service=str(_field(source, f["service"]) or "unknown"),
                message=str(_field(source, f["message"]) or ""), request_id=str(request_id) if request_id is not None else None,
                source_record_id=_document_id(hit, source)))
        notes = [f"{skipped} Elastic hits without a timestamp in {f['timestamp']} were skipped."] if skipped else []
        return PullResult(self.name, records[:limit], len(records) > limit, notes)


def _document_id(hit: dict[str, Any], source: dict[str, Any]) -> str:
    """The real index and document id (an index pattern can span several indices that reuse ids); hashed when long."""
    index, doc = hit.get("_index"), hit.get("_id")
    if not isinstance(doc, str) or not doc:
        return record_id(str(sorted(source.items(), key=lambda kv: kv[0])))
    key = f"{index}:{doc}" if isinstance(index, str) and index else doc
    return key if len(key) <= 200 else record_id(key)


def _field(source: dict[str, Any], path: str) -> Any:
    """A field by dotted name, whether the document nests it (`{"log": {"level": ...}}`) or stores it flat (`{"log.level": ...}`)."""
    if path in source:
        return source[path]
    node: Any = source
    for part in path.split("."):
        if not isinstance(node, dict) or part not in node:
            return None
        node = node[part]
    return node
