"""
Access tokens for Google Vertex AI from a service account key, without Google's SDK: a JWT signed with the account's
RSA key (RS256) is exchanged at the account's token_uri (RFC 7523). Tokens are cached per account until a minute before
they expire. Messages never contain the key.
"""

from __future__ import annotations

import base64
import json
import threading
import time
from typing import Any

import httpx
from cryptography.hazmat.primitives import hashes, serialization
from cryptography.hazmat.primitives.asymmetric import padding, rsa

from hauntops_worker.models.provider import ModelUnavailable

SCOPE = "https://www.googleapis.com/auth/cloud-platform"
DEFAULT_TOKEN_URI = "https://oauth2.googleapis.com/token"
LIFETIME_SECONDS = 3600

_cache: dict[tuple[str, str], tuple[str, float]] = {}
_lock = threading.Lock()


def clear_cache() -> None:
    with _lock:
        _cache.clear()


def parse_account(text: str) -> dict[str, str]:
    """The fields Vertex needs from a service account key, or ModelUnavailable saying what is wrong (never the key)."""
    try:
        data = json.loads(text)
    except (ValueError, TypeError):
        raise ModelUnavailable("The Vertex AI key must be a Google service account key (JSON).") from None
    if not isinstance(data, dict):
        raise ModelUnavailable("The Vertex AI key must be a Google service account key (JSON).")
    missing = [f for f in ("project_id", "client_email", "private_key") if not isinstance(data.get(f), str) or not data.get(f)]
    if missing:
        raise ModelUnavailable(f"The Vertex AI service account key has no {', '.join(missing)}.")
    raw_uri = data.get("token_uri")
    token_uri = raw_uri if isinstance(raw_uri, str) else DEFAULT_TOKEN_URI
    if not _is_https_url(token_uri):
        raise ModelUnavailable("The Vertex AI service account key's token_uri must be an https address.")
    return {"project_id": data["project_id"], "client_email": data["client_email"], "private_key": data["private_key"],
            "private_key_id": data.get("private_key_id") or "", "token_uri": token_uri}


def _is_https_url(text: str) -> bool:
    try:
        url = httpx.URL(text)
    except (httpx.InvalidURL, ValueError, TypeError):
        return False
    return url.scheme == "https" and bool(url.host)


def _b64(raw: bytes) -> str:
    return base64.urlsafe_b64encode(raw).rstrip(b"=").decode("ascii")


def _assertion(account: dict[str, str], now: int) -> str:
    try:
        key = serialization.load_pem_private_key(account["private_key"].encode(), password=None)
    except (ValueError, TypeError):
        raise ModelUnavailable("The Vertex AI service account's private key cannot be read.") from None
    if not isinstance(key, rsa.RSAPrivateKey):
        raise ModelUnavailable("The Vertex AI service account's private key is not an RSA key.")
    header: dict[str, Any] = {"alg": "RS256", "typ": "JWT"}
    if account["private_key_id"]:
        header["kid"] = account["private_key_id"]
    claims = {"iss": account["client_email"], "scope": SCOPE, "aud": account["token_uri"], "iat": now, "exp": now + LIFETIME_SECONDS}
    signing_input = f"{_b64(json.dumps(header, separators=(',', ':')).encode())}.{_b64(json.dumps(claims, separators=(',', ':')).encode())}"
    signature = key.sign(signing_input.encode("ascii"), padding.PKCS1v15(), hashes.SHA256())
    return f"{signing_input}.{_b64(signature)}"


def access_token(account: dict[str, str], client: httpx.Client) -> str:
    cache_key = (account["client_email"], account["private_key_id"])
    now = time.time()
    with _lock:
        cached = _cache.get(cache_key)
        if cached and cached[1] - 60 > now:
            return cached[0]
    try:
        response = client.post(account["token_uri"], data={
            "grant_type": "urn:ietf:params:oauth:grant-type:jwt-bearer", "assertion": _assertion(account, int(now))})
    except (httpx.HTTPError, httpx.InvalidURL) as ex:
        raise ModelUnavailable(f"Google's token endpoint could not be reached ({type(ex).__name__}).") from None
    if response.status_code != 200:
        raise ModelUnavailable(f"Google refused an access token for the Vertex AI service account (HTTP {response.status_code}).")
    try:
        data = response.json()
        token = data["access_token"]
        expires = float(data.get("expires_in", LIFETIME_SECONDS))
    except (ValueError, KeyError, TypeError):
        raise ModelUnavailable("Google's token endpoint returned no access token.") from None
    if not isinstance(token, str) or not token:
        raise ModelUnavailable("Google's token endpoint returned no access token.")
    with _lock:
        _cache[cache_key] = (token, now + expires)
    return token
