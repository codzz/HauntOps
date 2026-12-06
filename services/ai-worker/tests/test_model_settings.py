"""
Model providers chosen on the Settings page: the three wire protocols, keyless local servers, the retry for models
that refuse max_tokens, and the worker picking up stored settings before each job. All keys are test values.
"""

from __future__ import annotations

import base64
import json
import os
from datetime import UTC, datetime, timedelta
from typing import Any

import httpx
import psycopg
import pytest
from pydantic import SecretStr

from hauntops_worker.config import Settings
from hauntops_worker.models import LiveProvider, ModelRequest, ModelUnavailable, ReplayProvider, UnavailableProvider
from hauntops_worker.models.stored import ASSOCIATED_DATA, ProviderSource, mode_of
from hauntops_worker.secrets import protect

from .conftest import one, seed_job
from .test_processor import run_one

REQUEST = ModelRequest(agent="triage", system="sys", user="usr", output_schema={}, max_output_tokens=100)
KEY = os.urandom(32)


def capture(reply: dict[str, Any], status: int = 200) -> tuple[list[httpx.Request], httpx.MockTransport]:
    seen: list[httpx.Request] = []

    def handler(request: httpx.Request) -> httpx.Response:
        seen.append(request)
        return httpx.Response(status, json=reply)

    return seen, httpx.MockTransport(handler)


def openai_reply(content: str) -> dict[str, Any]:
    return {"choices": [{"message": {"role": "assistant", "content": content}}]}


def test_anthropic_uses_the_messages_api_and_unwraps_a_fenced_json_reply() -> None:
    seen, transport = capture({"content": [{"type": "text", "text": "```json\n{\"ok\": true}\n```"}]})
    provider = LiveProvider(provider="anthropic", model="anthropic-model-name", endpoint=None,
                            api_key=SecretStr("sk-ant-test"), timeout_seconds=5, transport=transport)
    result = provider.complete(REQUEST)
    assert json.loads(result.content) == {"ok": True}
    request = seen[0]
    assert str(request.url) == "https://api.anthropic.com/v1/messages"
    assert request.headers["x-api-key"] == "sk-ant-test"
    assert request.headers["anthropic-version"] == "2023-06-01"
    body = json.loads(request.content)
    assert body["system"] == "sys" and body["messages"] == [{"role": "user", "content": "usr"}]


def test_azure_openai_calls_the_deployment_with_api_version_and_api_key_header() -> None:
    seen, transport = capture(openai_reply("{}"))
    provider = LiveProvider(provider="azure-openai", model="my deployment", endpoint="https://res.openai.azure.com/",
                            api_key=SecretStr("azure-test"), timeout_seconds=5, transport=transport, api_version="2024-10-21")
    provider.complete(REQUEST)
    request = seen[0]
    assert request.url.raw_path.startswith(b"/openai/deployments/my%20deployment/chat/completions")
    assert request.url.params["api-version"] == "2024-10-21"
    assert request.headers["api-key"] == "azure-test"
    assert "model" not in json.loads(request.content)


def test_a_local_openai_compatible_server_runs_without_a_key() -> None:
    seen, transport = capture(openai_reply("{}"))
    provider = LiveProvider(provider="openai-compatible", model="llama3.1:8b", endpoint="http://localhost:11434/v1",
                            api_key=None, timeout_seconds=5, transport=transport)
    provider.complete(REQUEST)
    assert "authorization" not in seen[0].headers
    assert str(seen[0].url) == "http://localhost:11434/v1/chat/completions"


@pytest.mark.parametrize(("provider", "endpoint"), [("openai-compatible", None), ("openai-compatible", "https://api.openai.com/v1"),
                                                    ("anthropic", None)])
def test_hosted_providers_still_need_a_key(provider: str, endpoint: str | None) -> None:
    with pytest.raises(ModelUnavailable, match="API key"):
        LiveProvider(provider=provider, model="m", endpoint=endpoint, api_key=None, timeout_seconds=1)


def test_a_model_that_refuses_max_tokens_is_called_again_with_max_completion_tokens() -> None:
    bodies: list[dict[str, Any]] = []

    def handler(request: httpx.Request) -> httpx.Response:
        bodies.append(json.loads(request.content))
        if len(bodies) == 1:
            return httpx.Response(400, json={"error": {"message": "Unsupported parameter: 'max_tokens'. Use 'max_completion_tokens' instead."}})
        return httpx.Response(200, json=openai_reply("{}"))

    provider = LiveProvider(provider="openai-compatible", model="o5", endpoint=None, api_key=SecretStr("k"), timeout_seconds=5,
                            transport=httpx.MockTransport(handler))
    provider.complete(REQUEST)
    assert "max_tokens" in bodies[0] and "max_completion_tokens" in bodies[1] and "max_tokens" not in bodies[1]


def _store(conn: psycopg.Connection[Any], *, mode: str = "live", provider: str = "openai-compatible", model: str = "gpt-test",
           endpoint: str | None = "https://models.test/v1", key: str | None = "stored-test-key", updated: datetime | None = None) -> None:
    secret = protect(KEY, key, ASSOCIATED_DATA) if key else None
    with conn.transaction(), conn.cursor() as cur:
        cur.execute("DELETE FROM model_settings")
        cur.execute(
            """INSERT INTO model_settings (id, mode, provider, model, endpoint, api_version, secret_ciphertext, secret_hint, status,
                                           updated_at)
               VALUES (1, %s, %s, %s, %s, NULL, %s, NULL, 'NotTested', %s)""",
            (mode, provider, model, endpoint, secret, updated or datetime.now(UTC)))


def _source(settings: Settings, seen: list[httpx.Request], key: bytes | None = KEY) -> ProviderSource:
    def transport() -> httpx.MockTransport:
        return httpx.MockTransport(lambda r: (seen.append(r), httpx.Response(200, json=openai_reply("{}")))[1])
    return ProviderSource(environment=ReplayProvider(settings.recordings_dir), key=key, recordings_dir=settings.recordings_dir,
                          timeout_seconds=5, record_runs=False, transport_factory=transport)


def test_without_stored_settings_the_environment_provider_is_used(conn: psycopg.Connection[Any], settings: Settings) -> None:
    source = _source(settings, [])
    assert isinstance(source.current(conn), ReplayProvider)


def test_stored_settings_are_used_with_the_decrypted_key_and_rebuilt_when_they_change(conn: psycopg.Connection[Any],
                                                                                        settings: Settings) -> None:
    seen: list[httpx.Request] = []
    source = _source(settings, seen)
    first_time = datetime.now(UTC)
    _store(conn, updated=first_time)
    provider = source.current(conn)
    assert mode_of(provider) == "live"
    provider.complete(REQUEST)
    assert seen[-1].headers["authorization"] == "Bearer stored-test-key"
    assert source.current(conn) is provider  # unchanged row: same provider

    _store(conn, model="gpt-other", key="second-test-key", updated=first_time + timedelta(seconds=1))
    rebuilt = source.current(conn)
    assert rebuilt is not provider
    rebuilt.complete(REQUEST)
    assert seen[-1].headers["authorization"] == "Bearer second-test-key"
    assert json.loads(seen[-1].content)["model"] == "gpt-other"

    _store(conn, mode="replay", updated=first_time + timedelta(seconds=2))
    assert mode_of(source.current(conn)) == "replay"


def test_a_stored_key_without_the_encryption_key_gives_a_clear_reason(conn: psycopg.Connection[Any], settings: Settings) -> None:
    _store(conn)
    provider = _source(settings, [], key=None).current(conn)
    assert isinstance(provider, UnavailableProvider)
    assert "HAUNTOPS_ENCRYPTION_KEY" in provider.reason


def test_the_investigation_label_follows_the_model_the_worker_actually_uses(conn: psycopg.Connection[Any], settings: Settings) -> None:
    ids = seed_job(conn)
    with conn.transaction():
        conn.execute("UPDATE investigations SET model_origin = 'Live' WHERE id = %s", (ids["investigation"],))
    run_one(conn, settings, ReplayProvider(settings.recordings_dir))
    assert one(conn, "SELECT model_origin FROM investigations WHERE id = %s", ids["investigation"])["model_origin"] == "Recorded"


def test_the_ciphertext_format_matches_the_api() -> None:
    # protect() is the test twin of the API's SecretProtector (shared vectors in testdata/); the prefix is the contract.
    assert protect(KEY, "x", ASSOCIATED_DATA).startswith("v1:")
    assert base64.b64decode(protect(KEY, "x", ASSOCIATED_DATA)[3:])
