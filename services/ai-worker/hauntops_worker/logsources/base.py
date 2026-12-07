"""
Log source interface: reads a project's log records for a time window from a system the project already uses (Grafana
Loki, Elastic, Azure Monitor), so the log investigator can work without logs being pushed to HauntOps first.

Adapters only read. They return what the source holds; a source that cannot be read raises SourceUnavailable with a
message safe to show (never the credential), which becomes a limitation of the investigation.
"""

from __future__ import annotations

import hashlib
import time
from dataclasses import dataclass, field
from datetime import UTC, datetime
from typing import Any, Protocol

import httpx
from pydantic import SecretStr

from hauntops_worker.net.guard import OutboundRefused, check_url, guarded_transport

TIMEOUT = httpx.Timeout(30.0, connect=10.0)
MAX_RESPONSE_BYTES = 50_000_000
# A whole request, not each read: a server that trickles bytes cannot hold an investigation for hours.
REQUEST_DEADLINE_SECONDS = 60.0
USER_AGENT = "HauntOps/0.1 (+self-hosted)"

_LEVELS = {
    "trace": "Trace", "debug": "Debug", "dbug": "Debug", "info": "Info", "information": "Info", "informational": "Info", "notice": "Info",
    "warn": "Warn", "warning": "Warn", "error": "Error", "err": "Error", "eror": "Error",
    "fatal": "Fatal", "critical": "Fatal", "crit": "Fatal", "panic": "Fatal", "emergency": "Fatal", "emerg": "Fatal", "alert": "Fatal",
}


class SourceUnavailable(Exception):
    """The source cannot be read. The message names the source and the reason; it never contains a credential."""


@dataclass(frozen=True)
class PulledRecord:
    logged_at: datetime
    level: str  # a stored LogSeverity name: Trace, Debug, Info, Warn, Error, Fatal
    service: str
    message: str
    request_id: str | None
    source_record_id: str


@dataclass(frozen=True)
class PullResult:
    source: str
    records: list[PulledRecord]
    truncated: bool
    notes: list[str] = field(default_factory=list)


class LogPuller(Protocol):
    name: str  # stored as log_records.source

    def pull(self, start: datetime, end: datetime, services: list[str], limit: int) -> PullResult: ...


def clean(text: str) -> str:
    """Text safe to store: no NUL characters (PostgreSQL refuses them) and no lone surrogates (not encodable)."""
    if not text:
        return text
    return "".join("\ufffd" if 0xD800 <= ord(c) <= 0xDFFF else c for c in text.replace("\x00", ""))


def as_dict(value: object) -> dict[str, Any]:
    return value if isinstance(value, dict) else {}


def as_list(value: object) -> list[Any]:
    return value if isinstance(value, list) else []


def level_of(value: object) -> str:
    """A source's level name or syslog-style number mapped to a stored LogSeverity name. Unknown values are Info."""
    if isinstance(value, (int, float)) and not isinstance(value, bool):
        # Syslog severities: 0-2 fatal, 3 error, 4 warning, 5-6 info, 7 debug.
        n = int(value)
        return "Fatal" if n <= 2 else "Error" if n == 3 else "Warn" if n == 4 else "Info" if n <= 6 else "Debug"
    return _LEVELS.get(str(value or "").strip().lower(), "Info")


def record_id(*parts: str) -> str:
    """A stable id for a record that has none of its own, so a second pull of the same window inserts nothing twice."""
    return "sha256:" + hashlib.sha256("\x1f".join(parts).encode("utf-8")).hexdigest()


def parse_time(value: object) -> datetime | None:
    if not isinstance(value, str) or not value:
        return None
    try:
        parsed = datetime.fromisoformat(value.replace("Z", "+00:00"))
    except ValueError:
        return None
    return parsed if parsed.tzinfo else parsed.replace(tzinfo=UTC)


def client(base_url: str | None, allow_private: bool, transport: httpx.BaseTransport | None) -> httpx.Client:
    """An HTTP client for one source. A user-entered server is checked now and again at every connection."""
    if base_url is not None:
        try:
            check_url(base_url, allow_private)
        except OutboundRefused as ex:
            raise SourceUnavailable(str(ex)) from None
        if transport is None:
            transport = guarded_transport(allow_private)
    return httpx.Client(timeout=TIMEOUT, follow_redirects=False, transport=transport, headers={"User-Agent": USER_AGENT})


def auth_headers(auth: str, secret: SecretStr | None) -> dict[str, str]:
    if secret is None or auth == "none":
        return {}
    value = secret.get_secret_value()
    if auth == "bearer":
        return {"Authorization": f"Bearer {value}"}
    if auth == "basic":
        import base64

        return {"Authorization": "Basic " + base64.b64encode(value.encode("utf-8")).decode("ascii")}
    if auth == "apiKey":
        return {"Authorization": f"ApiKey {value}"}
    return {}


def send(http: httpx.Client, name: str, request: httpx.Request) -> Any:
    """Sends one request and returns its JSON. Every failure becomes SourceUnavailable naming the source."""
    try:
        started = time.monotonic()
        response = http.send(request, stream=True)
        try:
            body = bytearray()
            for chunk in response.iter_bytes():
                body.extend(chunk)
                if time.monotonic() - started > REQUEST_DEADLINE_SECONDS:
                    raise SourceUnavailable(f"{name} took longer than {int(REQUEST_DEADLINE_SECONDS)} seconds to answer.")
                if len(body) > MAX_RESPONSE_BYTES:
                    raise SourceUnavailable(f"{name}'s answer was larger than {MAX_RESPONSE_BYTES // 1_000_000} MB.")
        finally:
            response.close()
    except httpx.HTTPError as ex:
        raise SourceUnavailable(f"{name} could not be reached ({type(ex).__name__}).") from None
    status = response.status_code
    if status in (401, 403):
        raise SourceUnavailable(f"{name} refused the credential (HTTP {status}). Check it on the Integrations page.")
    if status == 429:
        raise SourceUnavailable(f"{name} is rate limiting requests (HTTP 429); the next investigation can try again.")
    if status != 200:
        raise SourceUnavailable(f"{name} answered HTTP {status}.")
    try:
        return httpx.Response(200, content=bytes(body)).json()
    except ValueError:
        raise SourceUnavailable(f"{name} answered with something other than its API (a sign-in page or a proxy, perhaps).") from None
