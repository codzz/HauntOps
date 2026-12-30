"""The model from `.env`: a provider's key only ever goes to that provider, also when no address is set."""

import json
import logging

import httpx
import pytest
from cryptography.hazmat.primitives import serialization
from cryptography.hazmat.primitives.asymmetric import rsa

from hauntops_worker.config import Settings
from hauntops_worker.main import build_provider
from hauntops_worker.models.provider import ModelRequest, ModelUnavailable

REQUEST = ModelRequest(agent="triage", system="s", user="u", output_schema={}, max_output_tokens=10)
KEY = "test-key-not-real-0123456789"


def service_account() -> str:
    pem = rsa.generate_private_key(public_exponent=65537, key_size=2048).private_bytes(
        serialization.Encoding.PEM, serialization.PrivateFormat.PKCS8, serialization.NoEncryption()).decode()
    return json.dumps({"type": "service_account", "project_id": "test-project", "client_email": "test@test-project.iam.gserviceaccount.com",
                       "private_key": pem, "token_uri": "https://oauth2.googleapis.com/token"})


@pytest.fixture
def hosts(monkeypatch: pytest.MonkeyPatch) -> list[str]:
    """The hosts called. Nothing leaves the test: every real connection is replaced."""
    seen: list[str] = []

    def handle(_: httpx.HTTPTransport, request: httpx.Request) -> httpx.Response:
        seen.append(request.url.host)
        if request.url.host == "oauth2.googleapis.com":
            return httpx.Response(200, json={"access_token": "test-token", "expires_in": 3600}, request=request)
        return httpx.Response(500, request=request)

    monkeypatch.setattr(httpx.HTTPTransport, "handle_request", handle)
    return seen


def call(monkeypatch: pytest.MonkeyPatch, *, provider: str | None, endpoint: str | None = None, key: str = KEY) -> str:
    """Calls the model that these settings describe and returns why it failed (the fake server never answers)."""
    values = {"HAUNTOPS_DATABASE_URL": "postgresql://unused", "HAUNTOPS_MODEL_MODE": "live", "HAUNTOPS_MODEL_NAME": "m",
              "HAUNTOPS_MODEL_API_KEY": key, "HAUNTOPS_MODEL_PROVIDER": provider, "HAUNTOPS_MODEL_ENDPOINT": endpoint}
    for name, value in values.items():
        monkeypatch.setenv(name, value or "")  # Compose passes unset settings as empty
    with pytest.raises(ModelUnavailable) as info:
        build_provider(Settings.from_env()).complete(REQUEST)
    return str(info.value)


@pytest.mark.parametrize(("provider", "endpoint", "host"), [
    ("anthropic", None, "api.anthropic.com"),
    (" Anthropic ", None, "api.anthropic.com"),
    ("anthropic", "https://proxy.test", "proxy.test"),
    ("bedrock", "eu-west-1", "bedrock-runtime.eu-west-1.amazonaws.com"),
    (None, None, "api.openai.com"),
    (None, "  ", "api.openai.com"),
    ("  ", None, "api.openai.com"),
    ("openai", None, "api.openai.com"),
    ("openai-compatible", None, "api.openai.com"),
    ("gemini", "https://generativelanguage.googleapis.com/v1beta/openai", "generativelanguage.googleapis.com"),
])
def test_the_key_goes_to_the_chosen_provider(
    monkeypatch: pytest.MonkeyPatch, hosts: list[str], provider: str | None, endpoint: str | None, host: str,
) -> None:
    call(monkeypatch, provider=provider, endpoint=endpoint)
    assert set(hosts) == {host}


def test_vertex_without_an_address_uses_googles(monkeypatch: pytest.MonkeyPatch, hosts: list[str]) -> None:
    call(monkeypatch, provider="vertex", key=service_account())
    assert set(hosts) == {"oauth2.googleapis.com", "us-central1-aiplatform.googleapis.com"}


@pytest.mark.parametrize("provider", ["bedrock", "gemini", "antropic", "azure-openai"])
def test_a_provider_that_needs_an_address_is_not_called_without_one(
    monkeypatch: pytest.MonkeyPatch, hosts: list[str], caplog: pytest.LogCaptureFixture, provider: str,
) -> None:
    with caplog.at_level(logging.INFO):
        reason = call(monkeypatch, provider=provider)
    assert hosts == []
    assert "HAUNTOPS_MODEL_ENDPOINT" in reason
    assert KEY not in reason + caplog.text
