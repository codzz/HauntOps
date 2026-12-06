"""The worker's heartbeat for the status page, and the sandbox reachability check. Test data only."""

from __future__ import annotations

from datetime import UTC, datetime
from typing import Any

import httpx
import psycopg

from hauntops_worker import __version__
from hauntops_worker.heartbeat import beat, sandbox_reachable

from .conftest import one


def test_a_heartbeat_is_one_row_per_worker_and_is_refreshed(conn: psycopg.Connection[Any]) -> None:
    started = datetime.now(UTC)
    beat(conn, worker_id="hb-test-worker", started_at=started, model_mode="replay", sandbox=None)
    first = one(conn, "SELECT * FROM worker_heartbeats WHERE worker_id = 'hb-test-worker'")
    beat(conn, worker_id="hb-test-worker", started_at=started, model_mode="live", sandbox=True)
    row = one(conn, "SELECT * FROM worker_heartbeats WHERE worker_id = 'hb-test-worker'")
    assert row["version"] == __version__ and row["model_mode"] == "live" and row["sandbox_reachable"] is True
    assert row["seen_at"] >= first["seen_at"]
    assert one(conn, "SELECT count(*) AS n FROM worker_heartbeats WHERE worker_id = 'hb-test-worker'")["n"] == 1


def test_sandbox_reachability() -> None:
    assert sandbox_reachable(None) is None
    assert sandbox_reachable("http://sandbox.test", httpx.MockTransport(lambda r: httpx.Response(200))) is True
    assert sandbox_reachable("http://sandbox.test", httpx.MockTransport(lambda r: httpx.Response(503))) is False

    def down(request: httpx.Request) -> httpx.Response:
        raise httpx.ConnectError("down (test)")

    assert sandbox_reachable("http://sandbox.test", httpx.MockTransport(down)) is False
