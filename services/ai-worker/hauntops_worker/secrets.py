"""
Reads integration credentials stored by the API (HauntOps.Infrastructure.Security.SecretProtector).

Format: "v1:" + base64(nonce[12] | ciphertext | tag[16]), AES-256-GCM with HAUNTOPS_ENCRYPTION_KEY, and associated
data that binds the ciphertext to its row. testdata/secret-protector-v1.json is checked by both test suites, so the
two implementations cannot drift apart. Decrypted values are returned to the caller only; they are never logged.
"""

from __future__ import annotations

import base64
import binascii
import uuid
from typing import Any

import psycopg
from cryptography.exceptions import InvalidTag
from cryptography.hazmat.primitives.ciphers.aead import AESGCM
from pydantic import SecretStr

_PREFIX = "v1:"
_NONCE = 12
_TAG = 16


class SecretUnavailable(Exception):
    """The credential cannot be read. The message is safe to show: it never contains the credential."""


class IntegrationNotConfigured(SecretUnavailable):
    """The project has no credential of this kind at all (as opposed to one that cannot be read)."""


def load_key(value: str | None) -> bytes | None:
    if not value or value.startswith("CHANGE_ME"):
        return None
    try:
        key = base64.b64decode(value.strip(), validate=True)
    except (binascii.Error, ValueError):
        raise SystemExit("HAUNTOPS_ENCRYPTION_KEY must be 32 random bytes encoded as base64.") from None
    if len(key) != 32:
        raise SystemExit(f"HAUNTOPS_ENCRYPTION_KEY must decode to 32 bytes; it decodes to {len(key)}.")
    return key


def unprotect(key: bytes, protected: str, associated_data: str) -> str:
    if not protected.startswith(_PREFIX):
        raise SecretUnavailable("The stored credential has an unknown format.")
    try:
        raw = base64.b64decode(protected[len(_PREFIX):], validate=True)
    except (binascii.Error, ValueError):
        raise SecretUnavailable("The stored credential is corrupt.") from None
    if len(raw) < _NONCE + _TAG:
        raise SecretUnavailable("The stored credential is truncated.")
    try:
        plain = AESGCM(key).decrypt(raw[:_NONCE], raw[_NONCE:], associated_data.encode("utf-8"))
    except InvalidTag:
        raise SecretUnavailable("The stored credential cannot be decrypted with this worker's HAUNTOPS_ENCRYPTION_KEY. "
                                "Check that the API and the worker use the same key, or save the credential again.") from None
    return plain.decode("utf-8")


def protect(key: bytes, plaintext: str, associated_data: str, nonce: bytes | None = None) -> str:
    """Used by tests to build fixtures; the API is the only writer in production."""
    import os

    n = nonce or os.urandom(_NONCE)
    return _PREFIX + base64.b64encode(n + AESGCM(key).encrypt(n, plaintext.encode("utf-8"), associated_data.encode("utf-8"))).decode()


def credentials_for(conn: psycopg.Connection[Any], project_id: uuid.UUID, key: bytes | None):  # noqa: ANN201
    """A credentials callback for repository adapters, scoped to one project."""
    return lambda kind: integration_secret(conn, project_id, kind, key)[0]


def config_for(conn: psycopg.Connection[Any], project_id: uuid.UUID):  # noqa: ANN201
    """The non-secret settings of a project's integrations, by kind ({} when there is none). Nothing is decrypted."""
    def read(kind: str) -> dict[str, Any]:
        with conn.transaction(), conn.cursor() as cur:
            cur.execute("SELECT config FROM integrations WHERE project_id = %s AND kind = %s", (project_id, kind))
            row = cur.fetchone()
        return dict(row["config"] or {}) if row else {}
    return read


def integration_secret(conn: psycopg.Connection[Any], project_id: uuid.UUID, kind: str, key: bytes | None) -> tuple[SecretStr, dict[str, Any]]:
    """The decrypted credential and non-secret settings of a project's integration of one kind."""
    with conn.transaction(), conn.cursor() as cur:
        cur.execute("SELECT id, kind, config, secret_ciphertext FROM integrations WHERE project_id = %s AND kind = %s",
                    (project_id, kind))
        row = cur.fetchone()
    if row is None or row["secret_ciphertext"] is None:
        raise IntegrationNotConfigured(f"The {kind} integration is not set up for this project. Configure it on the Integrations page.")
    if key is None:
        raise SecretUnavailable("HAUNTOPS_ENCRYPTION_KEY is not set on the worker, so integration credentials cannot be read.")
    # Same associated data as IntegrationEndpoints.AssociatedData in the API.
    secret = unprotect(key, row["secret_ciphertext"], f"integration:{row['id']}:{row['kind']}")
    return SecretStr(secret), dict(row["config"] or {})
