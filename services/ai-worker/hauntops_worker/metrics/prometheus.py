"""
Prometheus HTTP API, read only: `GET /api/v1/query_range` for the owner's PromQL queries. A user-entered server is
checked when the client is made and again at every connection.
"""

from __future__ import annotations

import math
import uuid
from dataclasses import dataclass, field
from datetime import UTC, datetime
from typing import Any

import httpx
import psycopg
from pydantic import SecretStr

from hauntops_worker.logsources.base import SourceUnavailable, auth_headers, clean, client, send
from hauntops_worker.secrets import SecretUnavailable, unprotect

NAME = "Prometheus"


@dataclass(frozen=True)
class Series:
    labels: dict[str, str]
    points: list[tuple[datetime, float]]


@dataclass(frozen=True)
class QueryResult:
    series: list[Series]
    notes: list[str] = field(default_factory=list)


class PrometheusClient:
    def __init__(self, base_url: str, auth: str, secret: SecretStr | None, transport: httpx.BaseTransport | None = None,
                 allow_private: bool = False) -> None:
        self._base = base_url.rstrip("/")
        self._auth = auth
        self._secret = secret
        self._http = client(self._base, allow_private, transport)

    def query_range(self, promql: str, start: datetime, end: datetime, step_seconds: int) -> QueryResult:
        request = self._http.build_request(
            "GET", f"{self._base}/api/v1/query_range",
            params={"query": promql, "start": f"{start.timestamp():.3f}", "end": f"{end.timestamp():.3f}", "step": str(step_seconds)},
            headers={"Accept": "application/json", **auth_headers(self._auth, self._secret)})
        data = send(self._http, NAME, request)
        if not isinstance(data, dict) or data.get("status") != "success" or not isinstance(data.get("data"), dict):
            raise SourceUnavailable(f"{NAME} did not return a result for the query.")
        result_type = data["data"].get("resultType")
        if not isinstance(result_type, str):
            raise SourceUnavailable(f"{NAME} did not return a result type for the query.")
        if result_type != "matrix":
            return QueryResult([], [f"returned a {result_type} instead of a range of series"])
        series: list[Series] = []
        dropped = 0
        result = data["data"].get("result")
        for item in result if isinstance(result, list) else []:
            if not isinstance(item, dict):
                continue
            points: list[tuple[datetime, float]] = []
            values = item.get("values")
            for value in values if isinstance(values, list) else []:
                try:
                    at, number = datetime.fromtimestamp(float(value[0]), tz=UTC), float(value[1])
                except (TypeError, ValueError, IndexError, KeyError, OverflowError, OSError):
                    continue
                if math.isfinite(number):
                    points.append((at, number))
                else:
                    dropped += 1
            metric = item.get("metric")
            labels = {clean(str(k)): clean(str(v)) for k, v in (metric.items() if isinstance(metric, dict) else [])}
            series.append(Series(labels, points))
        notes = [f"{dropped} NaN or infinite values were left out"] if dropped else []
        return QueryResult(series, notes)


def open_prometheus(conn: psycopg.Connection[Any], project_id: uuid.UUID, key: bytes | None,
                    allow_private: bool) -> tuple[PrometheusClient | None, list[dict[str, str]], str | None]:
    """The project's Prometheus client and queries, or (None, [], reason) when there is none or it cannot be opened."""
    with conn.transaction(), conn.cursor() as cur:
        cur.execute("SELECT id, kind, config, secret_ciphertext FROM integrations WHERE project_id = %s AND kind = 'Prometheus'", (project_id,))
        row = cur.fetchone()
    if row is None:
        return None, [], None
    config = dict(row["config"] or {})
    queries = [q for q in config.get("queries") or [] if isinstance(q, dict) and q.get("name") and q.get("query")]
    try:
        secret: SecretStr | None = None
        if row["secret_ciphertext"] is not None:
            if key is None:
                raise SecretUnavailable("HAUNTOPS_ENCRYPTION_KEY is not set on the worker, so its credential cannot be read.")
            secret = SecretStr(unprotect(key, row["secret_ciphertext"], f"integration:{row['id']}:{row['kind']}"))
        return PrometheusClient(str(config["baseUrl"]), str(config.get("auth") or "none"), secret, allow_private=allow_private), queries, None
    except (SecretUnavailable, SourceUnavailable) as ex:
        return None, queries, f"Prometheus was not read: {ex}"
    except KeyError:
        return None, queries, "Prometheus was not read: its saved settings are incomplete. Save them again on the Integrations page."
