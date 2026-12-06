"""
Housekeeping, at most once an hour between jobs. Without it the database only ever grows.

- Live-update messages (outbox_messages) are deleted a day after they were published. The durable history is in
  incident_events; the outbox is only the delivery queue for SignalR.
- Messages that used up their delivery attempts are counted and logged, so a broken live-update channel is visible.
- Stored log records older than HAUNTOPS_LOG_RETENTION_DAYS (by the time they were ingested) are deleted, in batches
  so no single statement holds locks for long. Demo records are kept: the demo would stop working without them.
  0 keeps records forever. Evidence that cites a record keeps its own excerpt, so reports stay readable.
"""

from __future__ import annotations

import logging
from dataclasses import dataclass
from typing import Any

import psycopg

log = logging.getLogger("hauntops.worker")

PUBLISHED_OUTBOX_KEEP_HOURS = 24
# Must match OutboxPublisher.MaxAttempts in the API.
OUTBOX_MAX_ATTEMPTS = 10
DELETE_BATCH = 5_000
MAX_BATCHES_PER_RUN = 20


@dataclass(frozen=True)
class MaintenanceResult:
    outbox_deleted: int
    outbox_undeliverable: int
    logs_deleted: int


def run_maintenance(conn: psycopg.Connection[Any], *, log_retention_days: int) -> MaintenanceResult:
    with conn.transaction(), conn.cursor() as cur:
        cur.execute("DELETE FROM outbox_messages WHERE published_at IS NOT NULL AND published_at < now() - make_interval(hours => %s)",
                    (PUBLISHED_OUTBOX_KEEP_HOURS,))
        outbox_deleted = cur.rowcount
        cur.execute("SELECT count(*) AS n FROM outbox_messages WHERE published_at IS NULL AND attempts >= %s", (OUTBOX_MAX_ATTEMPTS,))
        undeliverable = int(cur.fetchone()["n"])  # type: ignore[index]
    if undeliverable:
        log.warning("%d live-update message(s) could not be delivered after %d attempts. The events are stored; "
                    "open pages see them after a reload.", undeliverable, OUTBOX_MAX_ATTEMPTS)

    logs_deleted = 0
    if log_retention_days > 0:
        for _ in range(MAX_BATCHES_PER_RUN):
            with conn.transaction(), conn.cursor() as cur:
                cur.execute(
                    """
                    DELETE FROM log_records WHERE id IN (
                        SELECT id FROM log_records
                        WHERE origin <> 'Demo' AND ingested_at < now() - make_interval(days => %s)
                        LIMIT %s)
                    """,
                    (log_retention_days, DELETE_BATCH),
                )
                deleted = cur.rowcount
            logs_deleted += deleted
            if deleted < DELETE_BATCH:
                break
    if outbox_deleted or logs_deleted:
        log.info("Maintenance: deleted %d published live-update message(s) and %d log record(s) older than %d day(s).",
                 outbox_deleted, logs_deleted, log_retention_days)
    return MaintenanceResult(outbox_deleted, undeliverable, logs_deleted)
