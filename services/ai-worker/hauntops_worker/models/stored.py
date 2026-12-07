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
from decimal import Decimal
from typing import Any

import psycopg
from pydantic import SecretStr

from hauntops_worker.models.fallback import Entry, FallbackProvider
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
INSTALLATION_LABEL = "installation model"


def profile_associated_data(profile_id: Any) -> str:
    """Must match ModelProfileEndpoints.AssociatedData in the API."""
    return f"model-profile:{profile_id}"


@dataclass(frozen=True)
class StoredModel:
    mode: str
    provider: str
    model: str
    endpoint: str | None
    api_version: str | None
    secret_ciphertext: str | None
    updated_at: datetime
    fallback_profile_ids: tuple[Any, ...] = ()
    input_price_per_million: Decimal | None = None
    output_price_per_million: Decimal | None = None


@dataclass(frozen=True)
class StoredProfile:
    id: Any
    name: str
    provider: str
    model: str
    endpoint: str | None
    api_version: str | None
    secret_ciphertext: str | None
    input_price_per_million: Decimal | None
    output_price_per_million: Decimal | None
    updated_at: datetime


def load_stored(conn: psycopg.Connection[Any]) -> StoredModel | None:
    with conn.transaction(), conn.cursor() as cur:
        cur.execute("""SELECT mode, provider, model, endpoint, api_version, secret_ciphertext, updated_at, fallback_profile_ids,
                              input_price_per_million, output_price_per_million FROM model_settings WHERE id = 1""")
        row = cur.fetchone()
    return None if row is None else StoredModel(**{**row, "fallback_profile_ids": tuple(row["fallback_profile_ids"] or ())})


def _load_chain_profiles(conn: psycopg.Connection[Any], project_id: Any,
                         fallback_ids: tuple[Any, ...]) -> tuple[StoredProfile | None, list[StoredProfile]]:
    """The project's own profile (None when it has none or it was deleted) and the fallbacks that still exist, in order."""
    with conn.transaction(), conn.cursor() as cur:
        cur.execute("SELECT model_profile_id FROM projects WHERE id = %s", (project_id,))
        row = cur.fetchone()
        own_id = row["model_profile_id"] if row else None
        wanted = [*([own_id] if own_id else []), *fallback_ids]
        profiles: dict[Any, StoredProfile] = {}
        if wanted:
            cur.execute("""SELECT id, name, provider, model, endpoint, api_version, secret_ciphertext, input_price_per_million,
                                  output_price_per_million, updated_at FROM model_profiles WHERE id = ANY(%s)""", (wanted,))
            profiles = {r["id"]: StoredProfile(**r) for r in cur.fetchall()}
    return (profiles.get(own_id) if own_id else None), [profiles[i] for i in fallback_ids if i in profiles]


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
        self._profiles: dict[Any, tuple[datetime, ModelProvider]] = {}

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

    def for_project(self, conn: psycopg.Connection[Any], project_id: Any) -> ModelProvider:
        """
        The provider for one project's job: its own model if it chose one, otherwise the installation model, followed
        by the administrator's fallbacks. Replay mode replays recordings only, so it ignores both.
        """
        installation = self.current(conn)
        if mode_of(installation) == "replay":
            return installation
        stored = load_stored(conn)
        own, fallbacks = _load_chain_profiles(conn, project_id, stored.fallback_profile_ids if stored else ())
        entries: list[Entry] = []
        if own is not None:
            entries.append(self._profile_entry(own))
        elif stored is not None:
            entries.append(Entry(label=INSTALLATION_LABEL, provider=installation, identity="installation",
                                 input_price=stored.input_price_per_million, output_price=stored.output_price_per_million,
                                 profile_name=None))
        else:
            entries.append(Entry(label=INSTALLATION_LABEL, provider=installation, identity=None, input_price=None,
                                 output_price=None, profile_name=None))
        entries.extend(self._profile_entry(p) for p in fallbacks)
        return FallbackProvider(entries)

    def _profile_entry(self, p: StoredProfile) -> Entry:
        cached = self._profiles.get(p.id)
        if cached is None or cached[0] != p.updated_at:
            cached = (p.updated_at, self._build_profile(p))
            self._profiles[p.id] = cached
        return Entry(label=p.name, provider=cached[1], identity=f"profile:{p.id}",
                     input_price=p.input_price_per_million, output_price=p.output_price_per_million, profile_name=p.name)

    def _build_profile(self, p: StoredProfile) -> ModelProvider:
        api_key: SecretStr | None = None
        if p.secret_ciphertext is not None:
            if self._key is None:
                return UnavailableProvider(f"The key of model {p.name!r} is stored, but this worker has no HAUNTOPS_ENCRYPTION_KEY to read it.")
            try:
                api_key = SecretStr(unprotect(self._key, p.secret_ciphertext, profile_associated_data(p.id)))
            except SecretUnavailable as ex:
                return UnavailableProvider(f"The stored key cannot be used for model {p.name!r}: {ex}")
        try:
            live = LiveProvider(provider=p.provider, model=p.model, endpoint=p.endpoint, api_key=api_key, timeout_seconds=self._timeout,
                                api_version=p.api_version, source="settings",
                                transport=self._transport_factory() if self._transport_factory else None)
        except ModelUnavailable as ex:
            return UnavailableProvider(f"Model {p.name!r}: {ex}")
        return RecordingProvider(live, self._recordings_dir) if self._record_runs else live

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
    if isinstance(provider, FallbackProvider):
        return mode_of(provider.entries[0].provider)
    return "replay" if isinstance(provider, ReplayProvider) else "live"
