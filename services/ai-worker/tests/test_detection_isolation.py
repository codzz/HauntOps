"""
Property 18 (worker half): matching-log reads are project-scoped, and a detection cycle makes no outbound call.

Isolation: identical records (same service, message, level and logged_at) are ingested into two projects. Each
project gets exactly one Auto_Incident, and no detection record, link row or incident is shared between them. Every
cycle of one project runs under a recorder of the SQL it executes and the rows it fetches. The recorder checks that
every statement on a project table carries the cycle's project id, and that no parameter or fetched value is an
identifier of the other project. A data check backs this up. A second group has half the threshold in each project:
it stays below the threshold for each project alone but reaches it when both are counted together, so an unscoped
count would open a second incident.

No egress: `socket.socket.connect` / `connect_ex`, `socket.create_connection`, `socket.getaddrinfo` /
`gethostbyname`, `httpx.Client.send` / `httpx.AsyncClient.send` (httpx is the only HTTP client hauntops_worker
imports), `urllib.request.OpenerDirector.open` and, when installed, `requests.Session.send` all refuse every
destination other than the Postgres host and port of the test connection during whole detection cycles (claim, look-back
and live). The cycles still succeed, and no refused attempt is recorded.

Seeded `random.Random`; all data is test data in throwaway projects.

**Validates: Requirements 3.8, 14.1, 14.3, 14.4**
"""

from __future__ import annotations

import random
import re
import socket
import urllib.request
import uuid
from collections.abc import Iterator, Mapping
from contextlib import contextmanager
from dataclasses import dataclass, field
from datetime import UTC, datetime, timedelta
from typing import Any

import httpx
import psycopg
import pytest

from hauntops_worker.detection import (
    SOURCE,
    CycleResult,
    DetectionLimits,
    claim_next_detection,
    run_cycle,
    window_start,
)

from .conftest import (
    DETECTOR_WORKER,
    _all,
    burst_records,
    detection_limits,
    detection_links,
    detection_rows,
    incident_events_for,
    incidents_for,
    insert_logs,
    make_detection_due,
    run_detection_until_idle,
    seed_detection,
    seed_project,
)

SEED = 20261218
CASES = 8
MAX_CYCLES = 20

FULL_SERVICE = "payments"
HALF_SERVICE = "orders"
MESSAGES: tuple[str, ...] = (
    "Payment gateway timeout after 5000ms (test data)",
    "Order 4411 failed: inventory reservation rejected (test data)",
    "Search index unavailable, retry 3 of 3 (test data)",
    "Connection pool exhausted: 50 of 50 in use (test data)",
)

# Tables that hold project data. A statement naming any of them must be filtered by the cycle's project.
_PROJECT_TABLES = re.compile(
    r"\b(log_records|detection_records|detection_record_logs|detection_settings|detector_states|incidents|"
    r"incident_events|outbox_messages|project_services|projects)\b",
    re.IGNORECASE,
)
_READS_LOGS = re.compile(r"\bfrom\s+log_records\b", re.IGNORECASE)

# Every id-bearing table of a project, read to build the set of identifiers the other project's cycle must not touch.
_ID_QUERIES: tuple[str, ...] = (
    "SELECT id FROM log_records WHERE project_id = %s",
    "SELECT id FROM incidents WHERE project_id = %s",
    "SELECT id FROM detection_records WHERE project_id = %s",
    "SELECT id FROM project_services WHERE project_id = %s",
    "SELECT id FROM incident_events WHERE project_id = %s",
    "SELECT id FROM outbox_messages WHERE project_id = %s",
)


# ---------------------------------------------------------------------------------------------------------------------
# SQL recorder: every statement a cycle executes, its parameters and the rows fetched from it.
# ---------------------------------------------------------------------------------------------------------------------


@dataclass
class _Statement:
    sql: str
    params: Any
    rows: list[Any] = field(default_factory=list)


@dataclass
class _SqlRecorder:
    statements: list[_Statement] = field(default_factory=list)
    _last: dict[int, _Statement] = field(default_factory=dict)

    def _executed(self, cur: psycopg.Cursor[Any], query: Any, params: Any) -> None:
        statement = _Statement(sql=_sql_text(cur, query), params=params)
        self.statements.append(statement)
        self._last[id(cur)] = statement

    def _fetched(self, cur: psycopg.Cursor[Any], rows: list[Any]) -> None:
        statement = self._last.get(id(cur))
        assert statement is not None, "rows fetched from a cursor the recorder never saw execute"
        statement.rows.extend(rows)

    @contextmanager
    def recording(self) -> Iterator[None]:
        """Patch `psycopg.Cursor` (the class behind `conn.cursor()` and `conn.execute`) for the duration."""
        execute, executemany = psycopg.Cursor.execute, psycopg.Cursor.executemany
        fetchone, fetchmany, fetchall = psycopg.Cursor.fetchone, psycopg.Cursor.fetchmany, psycopg.Cursor.fetchall

        def _execute(cur: psycopg.Cursor[Any], query: Any, params: Any = None, **kwargs: Any) -> Any:
            self._executed(cur, query, params)
            return execute(cur, query, params, **kwargs)

        def _executemany(cur: psycopg.Cursor[Any], query: Any, params_seq: Any, **kwargs: Any) -> Any:
            params_list = list(params_seq)
            self._executed(cur, query, params_list)
            return executemany(cur, query, params_list, **kwargs)

        def _fetchone(cur: psycopg.Cursor[Any]) -> Any:
            row = fetchone(cur)
            self._fetched(cur, [] if row is None else [row])
            return row

        def _fetchmany(cur: psycopg.Cursor[Any], size: int = 0) -> Any:
            rows = fetchmany(cur, size)
            self._fetched(cur, list(rows))
            return rows

        def _fetchall(cur: psycopg.Cursor[Any]) -> Any:
            rows = fetchall(cur)
            self._fetched(cur, list(rows))
            return rows

        with pytest.MonkeyPatch.context() as mp:
            mp.setattr(psycopg.Cursor, "execute", _execute)
            mp.setattr(psycopg.Cursor, "executemany", _executemany)
            mp.setattr(psycopg.Cursor, "fetchone", _fetchone)
            mp.setattr(psycopg.Cursor, "fetchmany", _fetchmany)
            mp.setattr(psycopg.Cursor, "fetchall", _fetchall)
            yield


def _sql_text(cur: psycopg.Cursor[Any], query: Any) -> str:
    if isinstance(query, str):
        return query
    if isinstance(query, bytes):
        return query.decode("utf-8", errors="replace")
    try:
        return str(query.as_string(cur))
    except (AttributeError, TypeError, ValueError, psycopg.Error):  # unknown query object: keep something readable
        return repr(query)


def _scalars(value: Any) -> Iterator[Any]:
    """Every leaf value of parameters or rows: mappings, sequences and psycopg wrappers (Jsonb) are unpacked."""
    if isinstance(value, Mapping):
        for item in value.values():
            yield from _scalars(item)
    elif isinstance(value, list | tuple | set | frozenset):
        for item in value:
            yield from _scalars(item)
    elif type(value).__module__.startswith("psycopg") and hasattr(value, "obj"):
        yield from _scalars(value.obj)
    else:
        yield value


def _foreign_hits(values: Iterator[Any], foreign: set[uuid.UUID]) -> list[Any]:
    """Values that are, or (as text, for example a JSON payload) contain, an identifier of the other project."""
    texts = tuple(str(f) for f in foreign)
    hits: list[Any] = []
    for value in values:
        if isinstance(value, uuid.UUID):
            if value in foreign:
                hits.append(value)
        elif isinstance(value, str):
            lowered = value.lower()
            if any(t in lowered for t in texts):
                hits.append(value)
    return hits


def _project_ids(conn: psycopg.Connection[Any], project_id: uuid.UUID) -> set[uuid.UUID]:
    ids = {project_id}
    for query in _ID_QUERIES:
        ids |= {r["id"] for r in _all(conn, query, project_id)}
    return ids


def _assert_scoped(recorder: _SqlRecorder, project_id: uuid.UUID, foreign: set[uuid.UUID], context: str) -> None:
    """The recorded cycle filtered every project-table statement by its project and never saw a foreign id."""
    assert recorder.statements, f"{context}: the recorder saw no statement"
    assert any(_READS_LOGS.search(s.sql) for s in recorder.statements), f"{context}: the cycle never read log_records"
    for statement in recorder.statements:
        where = f"{context}: {' '.join(statement.sql.split())[:240]}"
        params = list(_scalars(statement.params))
        if _PROJECT_TABLES.search(statement.sql):
            assert project_id in {p for p in params if isinstance(p, uuid.UUID)}, \
                f"{where}: not filtered by the cycle's project"
        assert not _foreign_hits(iter(params), foreign), f"{where}: parameters name the other project"
        hits = _foreign_hits(_scalars(statement.rows), foreign)
        assert not hits, f"{where}: fetched a row of the other project ({hits[:3]})"


def _run_recorded(conn: psycopg.Connection[Any], project_id: uuid.UUID,
                  limits: DetectionLimits) -> tuple[list[CycleResult], _SqlRecorder]:
    """
    Like `run_detection_until_idle`, but only `run_cycle` runs under the recorder. The claim legitimately reads
    every project's detector_states row to pick the next due one; the cycle that follows must read only its own.
    """
    recorder = _SqlRecorder()
    results: list[CycleResult] = []
    for _ in range(MAX_CYCLES):
        make_detection_due(conn, project_id)
        claimed = claim_next_detection(conn, DETECTOR_WORKER, limits.lease_seconds)
        assert claimed is not None and claimed.project_id == project_id
        with recorder.recording():
            result = run_cycle(conn, claimed, DETECTOR_WORKER, limits)
        results.append(result)
        if result.status != "completed" or not result.pending:
            return results, recorder
    raise AssertionError(f"detection still pending after {MAX_CYCLES} cycles for project {project_id}")


# ---------------------------------------------------------------------------------------------------------------------
# Property 18: identical records in two projects.
# ---------------------------------------------------------------------------------------------------------------------


def _records(rng: random.Random, base: datetime, full: int, half: int) -> list[dict[str, Any]]:
    """One group at or above the threshold and one at half of it, in the same window, in a shuffled order."""
    full_message, half_message = rng.sample(MESSAGES, 2)
    records = [{"at": base + timedelta(seconds=k + 1), "service": FULL_SERVICE, "message": full_message,
                "level": rng.choice(("Error", "Fatal"))} for k in range(full)]
    records += [{"at": base + timedelta(seconds=k + 1), "service": HALF_SERVICE, "message": half_message,
                 "level": rng.choice(("Error", "Fatal"))} for k in range(half)]
    rng.shuffle(records)
    return records


def _assert_own_data(conn: psycopg.Connection[dict[str, Any]], project_id: uuid.UUID, other_id: uuid.UUID,
                     full_ids: set[uuid.UUID], context: str) -> tuple[dict[str, Any], dict[str, Any]]:
    """The project's one Auto_Incident, detection record, links and event belong to it alone."""
    [incident] = incidents_for(conn, project_id, source=SOURCE)
    assert incident["project_id"] == project_id, context
    [row] = detection_rows(conn, project_id)
    assert (row["outcome"], row["incident_id"], row["service"]) == ("Opened", incident["id"], FULL_SERVICE), context
    assert row["record_count"] == len(full_ids), f"{context}: the burst counted another project's records"
    assert set(row["log_record_ids"]) == full_ids, context

    links = detection_links(conn, project_id)
    assert {link["log_project_id"] for link in links} == {project_id}, f"{context}: linked another project's log"
    assert {link["detection_record_id"] for link in links} == {row["id"]}, context
    assert {link["log_record_id"] for link in links} == full_ids, context

    # From the other side: every link to this project's logs, and every record of this project's incident, is its own.
    linking = _all(conn, """SELECT r.project_id FROM detection_record_logs l
                            JOIN detection_records r ON r.id = l.detection_record_id
                            JOIN log_records lr ON lr.id = l.log_record_id
                            WHERE lr.project_id = %s""", project_id)
    assert {r["project_id"] for r in linking} == {project_id}, f"{context}: another project linked this project's logs"
    pointing = _all(conn, """SELECT r.project_id FROM detection_records r JOIN incidents i ON i.id = r.incident_id
                             WHERE i.project_id = %s""", project_id)
    assert [r["project_id"] for r in pointing] == [project_id], f"{context}: another project used this incident"

    [event] = incident_events_for(conn, incident["id"])
    assert (event["type"], event["project_id"], event["outbox_count"]) == ("incident.created", project_id, 1), context
    assert str(other_id) not in str(event["payload"]), context
    return incident, row


def test_identical_records_in_two_projects_stay_in_their_own_project(conn: psycopg.Connection[dict[str, Any]]) -> None:
    """
    Seeded cases alternate look-back records (ingested before enabling) and live records (ingested after), with a
    random threshold, window, project origin, ingestion order and order in which the two projects run.

    **Validates: Requirements 3.8, 14.1, 14.3**
    """
    rng = random.Random(SEED)
    limits = detection_limits()
    for i in range(CASES):
        mode = ("look_back", "live")[i % 2]
        origin = rng.choice(("Live", "Demo"))
        threshold = rng.randint(2, 6)
        window = rng.choice((1, 5, 15))
        full = threshold + rng.randint(0, 3)
        half = (threshold + 1) // 2  # below the threshold for one project, at or above it for both together
        base = window_start(datetime.now(UTC) - timedelta(hours=rng.randint(1, 6)), window)
        records = _records(rng, base, full, half)
        context = (f"case {i} (seed {SEED}): mode={mode} origin={origin} threshold={threshold} window={window} "
                   f"full={full} half={half}")

        a = seed_project(conn, origin=origin, services=(FULL_SERVICE,), name=f"isolation A {i} (test data)")
        b = seed_project(conn, origin=origin, services=(FULL_SERVICE,), name=f"isolation B {i} (test data)")
        ingest_order = rng.sample((a, b), 2)
        ids: dict[uuid.UUID, list[uuid.UUID]] = {}
        # Look-back records are ingested before enabling; live records after it.
        for step in (("ingest", "enable") if mode == "look_back" else ("enable", "ingest")):
            for pid in (ingest_order if step == "ingest" else (a, b)):
                if step == "ingest":
                    ids[pid] = insert_logs(conn, pid, records)
                else:
                    seed_detection(conn, pid, threshold=threshold, window_minutes=window, look_back_hours=24,
                                   cooldown_minutes=30)
        full_ids = {pid: {rid for rid, r in zip(ids[pid], records, strict=True) if r["service"] == FULL_SERVICE}
                    for pid in (a, b)}

        for pid in rng.sample((a, b), 2):
            other = b if pid == a else a
            foreign = _project_ids(conn, other)
            results, recorder = _run_recorded(conn, pid, limits)
            where = f"{context} project={'A' if pid == a else 'B'}"
            assert results[-1].status == "completed" and not results[-1].pending, where
            assert sum(r.records_scanned for r in results) == len(records), f"{where}: scanned another project's rows"
            assert sum(r.incidents_opened for r in results) == 1, where
            _assert_scoped(recorder, pid, foreign, where)

        incident_a, row_a = _assert_own_data(conn, a, b, full_ids[a], f"{context} project=A")
        incident_b, row_b = _assert_own_data(conn, b, a, full_ids[b], f"{context} project=B")
        assert incident_a["id"] != incident_b["id"], context
        assert incident_a["idempotency_key"] != incident_b["idempotency_key"], context
        assert row_a["id"] != row_b["id"], context
        assert row_a["message_pattern"] == row_b["message_pattern"], f"{context}: identical input, same pattern"
        assert not full_ids[a] & full_ids[b], context


# ---------------------------------------------------------------------------------------------------------------------
# No egress.
# ---------------------------------------------------------------------------------------------------------------------


class _EgressBlocked(OSError):
    pass


@dataclass
class _EgressGuard:
    """Refuses, and records, every outbound attempt except to the test database's host and port."""

    hosts: frozenset[str]
    port: int
    attempts: list[str] = field(default_factory=list)

    @classmethod
    def for_connection(cls, conn: psycopg.Connection[Any]) -> _EgressGuard:
        host, port = conn.info.host, int(conn.info.port)
        hosts = {host, conn.info.hostaddr or ""}
        hosts |= {str(info[4][0]) for info in socket.getaddrinfo(host, port, type=socket.SOCK_STREAM)}
        return cls(hosts=frozenset(h for h in hosts if h), port=port)

    def _allows(self, address: Any) -> bool:
        return (isinstance(address, tuple) and len(address) >= 2 and str(address[0]) in self.hosts
                and int(address[1]) == self.port)

    def _allows_host(self, host: Any) -> bool:
        if isinstance(host, bytes):
            host = host.decode("ascii", errors="replace")
        return host is None or str(host) in self.hosts

    def _refuse(self, what: str) -> _EgressBlocked:
        self.attempts.append(what)
        return _EgressBlocked(f"outbound call blocked by the test: {what}")

    @contextmanager
    def active(self) -> Iterator[None]:
        connect, connect_ex = socket.socket.connect, socket.socket.connect_ex
        create_connection, getaddrinfo = socket.create_connection, socket.getaddrinfo
        gethostbyname, gethostbyname_ex = socket.gethostbyname, socket.gethostbyname_ex

        def _connect(sock: socket.socket, address: Any) -> None:
            if not self._allows(address):
                raise self._refuse(f"socket.connect {address!r}")
            connect(sock, address)

        def _connect_ex(sock: socket.socket, address: Any) -> int:
            if not self._allows(address):
                raise self._refuse(f"socket.connect_ex {address!r}")
            return connect_ex(sock, address)

        def _create_connection(address: Any, *args: Any, **kwargs: Any) -> socket.socket:
            if not self._allows(address):
                raise self._refuse(f"socket.create_connection {address!r}")
            return create_connection(address, *args, **kwargs)

        def _getaddrinfo(host: Any, port: Any, *args: Any, **kwargs: Any) -> Any:
            if not self._allows_host(host):
                self.attempts.append(f"socket.getaddrinfo {host!r}")
                raise socket.gaierror(f"name resolution blocked by the test: {host!r}")
            return getaddrinfo(host, port, *args, **kwargs)

        def _gethostbyname(host: str) -> str:
            if not self._allows_host(host):
                raise self._refuse(f"socket.gethostbyname {host!r}")
            return gethostbyname(host)

        def _gethostbyname_ex(host: str) -> Any:
            if not self._allows_host(host):
                raise self._refuse(f"socket.gethostbyname_ex {host!r}")
            return gethostbyname_ex(host)

        def _httpx_send(client: httpx.Client, request: httpx.Request, *args: Any, **kwargs: Any) -> httpx.Response:
            raise self._refuse(f"httpx {request.method} {request.url}")

        async def _httpx_send_async(client: httpx.AsyncClient, request: httpx.Request, *args: Any,
                                    **kwargs: Any) -> httpx.Response:
            raise self._refuse(f"httpx async {request.method} {request.url}")

        def _urllib_open(opener: urllib.request.OpenerDirector, url: Any, *args: Any, **kwargs: Any) -> Any:
            target = url.full_url if isinstance(url, urllib.request.Request) else url
            raise self._refuse(f"urllib {target}")

        with pytest.MonkeyPatch.context() as mp:
            mp.setattr(socket.socket, "connect", _connect)
            mp.setattr(socket.socket, "connect_ex", _connect_ex)
            mp.setattr(socket, "create_connection", _create_connection)
            mp.setattr(socket, "getaddrinfo", _getaddrinfo)
            mp.setattr(socket, "gethostbyname", _gethostbyname)
            mp.setattr(socket, "gethostbyname_ex", _gethostbyname_ex)
            mp.setattr(httpx.Client, "send", _httpx_send)
            mp.setattr(httpx.AsyncClient, "send", _httpx_send_async)
            mp.setattr(urllib.request.OpenerDirector, "open", _urllib_open)
            try:  # hauntops_worker does not import requests; block it anyway when a test dependency installed it
                import requests
            except ImportError:
                pass
            else:
                def _requests_send(session: Any, request: Any, *args: Any, **kwargs: Any) -> Any:
                    raise self._refuse(f"requests {request.method} {request.url}")

                mp.setattr(requests.Session, "send", _requests_send)
            yield

    def probe(self) -> None:
        """Prove the patches are in place: each kind of outbound call is refused and recorded."""
        with pytest.raises(OSError):
            socket.create_connection(("192.0.2.1", 9), timeout=0.5)
        with socket.socket(socket.AF_INET, socket.SOCK_STREAM) as sock, pytest.raises(OSError):
            sock.connect(("198.51.100.1", 443))
        with pytest.raises(OSError):
            socket.getaddrinfo("example.com", 443)
        with httpx.Client() as client, pytest.raises(OSError):
            client.get("https://example.com/")
        with pytest.raises(OSError):
            urllib.request.urlopen("https://example.com/", timeout=0.5)
        assert len(self.attempts) == 5, self.attempts
        self.attempts.clear()


def test_detection_cycles_make_no_outbound_call(conn: psycopg.Connection[dict[str, Any]]) -> None:
    """
    A look-back burst and a live burst in a Live project, detected by whole cycles (claim included) while every
    outbound path is refused. The cycles succeed and open both incidents, and nothing tried to leave the host.

    **Validates: Requirements 14.4**
    """
    rng = random.Random(SEED + 1)
    project_id = seed_project(conn, origin="Live", services=(FULL_SERVICE,), name="no-egress project (test data)")
    base = window_start(datetime.now(UTC) - timedelta(hours=2), 5)
    look_back_message, live_message = rng.sample(MESSAGES, 2)
    insert_logs(conn, project_id, burst_records(FULL_SERVICE, look_back_message, base, 4), origin="Live")
    seed_detection(conn, project_id, threshold=4, window_minutes=5, look_back_hours=24)
    insert_logs(conn, project_id, burst_records(HALF_SERVICE, live_message, base + timedelta(minutes=30), 4,
                                                level="Fatal"), origin="Live")

    guard = _EgressGuard.for_connection(conn)
    with guard.active():
        guard.probe()
        results = run_detection_until_idle(conn, project_id, limits=detection_limits())

    assert guard.attempts == [], f"the detection cycle tried to leave the host: {guard.attempts}"
    assert results and results[-1].status == "completed" and not results[-1].pending, results
    assert results[-1].look_back_state == "Completed", results
    assert sum(r.incidents_opened for r in results) == 2, results
    assert sum(r.look_back_opened for r in results) == 1, results
    assert all(r.error is None for r in results), results
    incidents = incidents_for(conn, project_id, source=SOURCE)
    assert len(incidents) == 2 and {i["origin"] for i in incidents} == {"Live"}
