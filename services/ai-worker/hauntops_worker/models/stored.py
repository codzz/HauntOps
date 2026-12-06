"""
Model settings saved by an administrator on the Settings page (table model_settings, written only by the API).

When a row exists it replaces the HAUNTOPS_MODEL_* environment settings. The worker reads it before every job and
rebuilds its provider only when the row changed, so a change in the UI applies to the next investigation without a
restart. The API key is decrypted here and handed to the provider; it is never logged.
"""

from __future__ import annotations

import logging
from collections.abc import Callable
from dataclasses import dataclass
from datetime import datetime
from typing import Any

import psycopg
from pydantic import SecretStr

from hauntops_worker.models.provider import (
    LiveProvider,
    ModelProvider,
    ModelUnavailable,
    RecordingProvider,
    ReplayProvider,
    UnavailableProvider,
)
from hauntops_worker.secrets import SecretUnavailable, unprotect

log = logging.getLogger("hauntops.worker")

# Must match ModelEndpoints.AssociatedData in the API.
ASSOCIATED_DATA = "model-settings:1"


@dataclass(frozen=True)
class StoredModel:
    mode: str
    provider: str
    model: str
    endpoint: str | None
    api_version: str | None
    secret_ciphertext: str | None
    updated_at: datetime


def load_stored(conn: psycopg.Connection[Any]) -> StoredModel | None:
    with conn.transaction(), conn.cursor() as cur:
        cur.execute("SELECT mode, provider, model, endpoint, api_version, secret_ciphertext, updated_at FROM model_settings WHERE id = 1")
        row = cur.fetchone()
    return None if row is None else StoredModel(**row)


class ProviderSource:
    """Returns the provider for the next job: the stored settings if there are any, otherwise the environment's."""

    def __init__(self, *, environment: ModelProvider, key: bytes | None, recordings_dir: Any, timeout_seconds: float,
                 record_runs: bool, transport_factory: Callable[[], Any] | None = None) -> None:
        self._environment = environment
        self._key = key
        self._recordings_dir = recordings_dir
        self._timeout = timeout_seconds
        self._record_runs = record_runs
        self._transport_factory = transport_factory
        self._cached: tuple[datetime, ModelProvider] | None = None

    def current(self, conn: psycopg.Connection[Any]) -> ModelProvider:
        stored = load_stored(conn)
        if stored is None:
            self._cached = None
            return self._environment
        if self._cached is not None and self._cached[0] == stored.updated_at:
            return self._cached[1]
        provider = self._build(stored)
        self._cached = (stored.updated_at, provider)
        return provider

    def _build(self, s: StoredModel) -> ModelProvider:
        if s.mode != "live":
            log.info("Model settings from the Settings page: replay mode (recorded runs only).")
            return ReplayProvider(self._recordings_dir)
        api_key: SecretStr | None = None
        if s.secret_ciphertext is not None:
            if self._key is None:
                return UnavailableProvider("The model API key is stored, but this worker has no HAUNTOPS_ENCRYPTION_KEY to read it.")
            try:
                api_key = SecretStr(unprotect(self._key, s.secret_ciphertext, ASSOCIATED_DATA))
            except SecretUnavailable as ex:
                return UnavailableProvider(f"The stored model API key cannot be used: {ex}")
        try:
            live = LiveProvider(provider=s.provider, model=s.model, endpoint=s.endpoint, api_key=api_key,
                                timeout_seconds=self._timeout, api_version=s.api_version, source="settings",
                                transport=self._transport_factory() if self._transport_factory else None)
        except ModelUnavailable as ex:
            log.error("Model settings from the Settings page are incomplete: %s", ex)
            return UnavailableProvider(str(ex))
        log.info("Model settings from the Settings page: live (%s, model %s).", s.provider, s.model)
        return RecordingProvider(live, self._recordings_dir) if self._record_runs else live


def mode_of(provider: ModelProvider) -> str:
    """"replay" when model output can only come from recordings, otherwise "live"."""
    return "replay" if isinstance(provider, ReplayProvider) else "live"
