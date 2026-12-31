"""Log sources a project has connected on the Integrations page, opened for one investigation."""

from __future__ import annotations

import uuid
from typing import Any

import psycopg
from pydantic import SecretStr

from hauntops_worker.logsources.azure_monitor import AzureMonitorSource
from hauntops_worker.logsources.base import LogPuller, PulledRecord, PullResult, SourceUnavailable
from hauntops_worker.logsources.elastic import ElasticSource
from hauntops_worker.logsources.loki import LokiSource
from hauntops_worker.secrets import SecretUnavailable, unprotect

__all__ = ["LogPuller", "PullResult", "PulledRecord", "SourceUnavailable", "open_log_pullers"]

_ADAPTERS: dict[str, type[LokiSource] | type[ElasticSource] | type[AzureMonitorSource]] = {
    "Loki": LokiSource, "Elastic": ElasticSource, "AzureMonitor": AzureMonitorSource,
}
LABELS = {"Loki": "Loki", "Elastic": "Elastic", "AzureMonitor": "Azure Monitor"}


def open_log_pullers(conn: psycopg.Connection[Any], project_id: uuid.UUID, key: bytes | None,
                     allow_private: bool) -> tuple[list[LogPuller], list[str]]:
    """
    The project's connected log sources, and a note for each one that could not be opened (an unreadable credential,
    a refused address). Scoped to the one project. Credentials are decrypted here and held only by the adapters.
    """
    with conn.transaction(), conn.cursor() as cur:
        cur.execute("SELECT id, kind, config, secret_ciphertext FROM integrations WHERE project_id = %s AND kind = ANY(%s) ORDER BY kind",
                    (project_id, list(_ADAPTERS)))
        rows = cur.fetchall()
    pullers: list[LogPuller] = []
    notes: list[str] = []
    for row in rows:
        label = LABELS[row["kind"]]
        try:
            secret: SecretStr | None = None
            if row["secret_ciphertext"] is not None:
                if key is None:
                    raise SecretUnavailable("HAUNTOPS_ENCRYPTION_KEY is not set on the worker, so its credential cannot be read.")
                # Same associated data as IntegrationEndpoints.AssociatedData in the API.
                secret = SecretStr(unprotect(key, row["secret_ciphertext"], f"integration:{row['id']}:{row['kind']}"))
            pullers.append(_ADAPTERS[row["kind"]](dict(row["config"] or {}), secret, allow_private=allow_private))
        except (SecretUnavailable, SourceUnavailable) as ex:
            notes.append(f"{label} was not read: {ex}")
        except (KeyError, TypeError, ValueError):
            notes.append(f"{label} was not read: its saved settings are incomplete. Save them again on the Integrations page.")
    return pullers, notes
