"""
The worker's sign of life for the administrators' status page (table worker_heartbeats, created by the API's migrations).
Written every 30 seconds between jobs. While a long job runs the row is not refreshed, so the status page may briefly
show the worker as not responding during an investigation. Records the worker's version, the model mode it would use
for the next job, and whether the test sandbox answers its health check.
"""

from __future__ import annotations

import logging
from datetime import UTC, datetime
from typing import Any

import httpx
import psycopg

from hauntops_worker import __version__

log = logging.getLogger("hauntops.worker")

INTERVAL_SECONDS = 30


def sandbox_reachable(sandbox_url: str | None, transport: httpx.BaseTransport | None = None) -> bool | None:
    if not sandbox_url:
        return None
    try:
        with httpx.Client(timeout=3, transport=transport) as client:
            return client.get(sandbox_url.rstrip("/") + "/health").status_code == 200
    except httpx.HTTPError:
        return False


def beat(conn: psycopg.Connection[Any], *, worker_id: str, started_at: datetime, model_mode: str, sandbox: bool | None) -> None:
    with conn.transaction(), conn.cursor() as cur:
        cur.execute(
            """
            INSERT INTO worker_heartbeats (worker_id, version, model_mode, sandbox_reachable, started_at, seen_at)
            VALUES (%s, %s, %s, %s, %s, %s)
            ON CONFLICT (worker_id) DO UPDATE SET version = EXCLUDED.version, model_mode = EXCLUDED.model_mode,
                sandbox_reachable = EXCLUDED.sandbox_reachable, seen_at = EXCLUDED.seen_at
            """,
            (worker_id, __version__, model_mode, sandbox, started_at, datetime.now(UTC)),
        )
