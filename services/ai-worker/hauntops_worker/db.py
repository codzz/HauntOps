"""PostgreSQL access. The worker reads and writes rows; it never creates or migrates schema."""

from __future__ import annotations

import json
import re
import uuid
from typing import Any, Literal

import psycopg
from psycopg.rows import dict_row

Origin = Literal["Live", "Demo", "Recorded"]
_EVENT_TYPE = re.compile(r"^[a-z][a-z0-9_]*(\.[a-z][a-z0-9_]*)+$")


def connect(url: str) -> psycopg.Connection[dict[str, Any]]:
    return psycopg.connect(url, row_factory=dict_row, autocommit=False)


def append_event(
    cur: psycopg.Cursor[Any],
    *,
    project_id: uuid.UUID,
    incident_id: uuid.UUID,
    investigation_id: uuid.UUID | None = None,
    event_type: str,
    payload: dict[str, Any],
    origin: Origin,
) -> uuid.UUID:
    """
    Insert an event and its outbox row in the caller's transaction. The API's outbox publisher
    broadcasts it after commit. See docs/contracts.md. `investigation_id` is None for incident-level
    events that belong to no investigation (for example the log detector's `incident.created`).
    """
    if not _EVENT_TYPE.match(event_type):
        raise ValueError(f"Invalid event type: {event_type!r}")
    event_id = uuid.uuid4()
    cur.execute(
        """
        INSERT INTO incident_events (id, project_id, incident_id, investigation_id, type, payload, origin, created_at)
        VALUES (%s, %s, %s, %s, %s, %s::jsonb, %s, now())
        """,
        (event_id, project_id, incident_id, investigation_id, event_type, json.dumps(payload), origin),
    )
    cur.execute(
        """
        INSERT INTO outbox_messages (id, project_id, type, payload, created_at, attempts)
        VALUES (%s, %s, 'incident_event.persisted', %s::jsonb, now(), 0)
        """,
        (uuid.uuid4(), project_id, json.dumps({"eventId": str(event_id)})),
    )
    return event_id
