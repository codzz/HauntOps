"""
Amazon Bedrock (Converse API with a Bedrock API key) and Google Vertex AI (service account, generateContent). The
service account below uses an RSA key made for the test; every key and token is a test value.
"""

from __future__ import annotations

import base64
import json
from typing import Any

import httpx
import pytest
from cryptography.hazmat.primitives import hashes, serialization
from cryptography.hazmat.primitives.asymmetric import padding, rsa
from pydantic import SecretStr

from hauntops_worker.models import LiveProvider, ModelRequest, ModelUnavailable
from hauntops_worker.models import google

REQUEST = ModelRequest(agent="triage", system="sys", user="usr", output_schema={}, max_output_tokens=100)

PRIVATE_KEY = rsa.generate_private_key(public_exponent=65537, key_size=2048)
SERVICE_ACCOUNT = json.dumps({
    "type": "service_account",
    "project_id": "test-project",
    "private_key_id": "test-key-id",
    "private_key": PRIVATE_KEY.private_bytes(serialization.Encoding.PEM, serialization.PrivateFormat.PKCS8,
                                             serialization.NoEncryption()).decode(),
    "client_email": "hauntops@test-project.iam.gserviceaccount.com",
    "token_uri": "https://oauth2.googleapis.com/token",
})


def _b64(part: str) -> bytes:
    return base64.urlsafe_b64decode(part + "=" * (-len(part) % 4))


# ---- Bedrock -------------------------------------------------------------------------------------------------

def test_bedrock_calls_converse_in_the_region_with_the_api_key() -> None:
    seen: list[httpx.Request] = []

    def handler(request: httpx.Request) -> httpx.Response:
        seen.append(request)
        return httpx.Response(200, json={"output": {"message": {"role": "assistant", "content": [{"text": "{\"ok\": true}"}]}},
                                         "usage": {"inputTokens": 40, "outputTokens": 9}})

    provider = LiveProvider(provider="bedrock", model="anthropic.claude-test-v1:0", endpoint="eu-west-1",
                            api_key=SecretStr("bedrock-test-key"), timeout_seconds=5, transport=httpx.MockTransport(handler))
    result = provider.complete(REQUEST)

    assert json.loads(result.content) == {"ok": True}
    assert (result.input_tokens, result.output_tokens) == (40, 9)
    request = seen[0]
    assert str(request.url) == "https://bedrock-runtime.eu-west-1.amazonaws.com/model/anthropic.claude-test-v1%3A0/converse"
    assert request.headers["authorization"] == "Bearer bedrock-test-key"
    body = json.loads(request.content)
    assert body["system"] == [{"text": "sys"}]
    assert body["messages"] == [{"role": "user", "content": [{"text": "usr"}]}]
    assert body["inferenceConfig"] == {"maxTokens": 100, "temperature": 0}


def test_bedrock_accepts_a_full_endpoint_and_needs_a_key_and_region() -> None:
    seen: list[httpx.Request] = []
    transport = httpx.MockTransport(lambda r: (seen.append(r), httpx.Response(200, json={
        "output": {"message": {"content": [{"text": "{}"}]}}}))[1])
    LiveProvider(provider="bedrock", model="m", endpoint="https://bedrock.internal.example.test/", api_key=SecretStr("k"),
                 timeout_seconds=5, transport=transport).complete(REQUEST)
    assert str(seen[0].url) == "https://bedrock.internal.example.test/model/m/converse"
    with pytest.raises(ModelUnavailable, match="API key"):
        LiveProvider(provider="bedrock", model="m", endpoint="us-east-1", api_key=None, timeout_seconds=5)
    with pytest.raises(ModelUnavailable, match="region"):
        LiveProvider(provider="bedrock", model="m", endpoint=None, api_key=SecretStr("k"), timeout_seconds=5)


# ---- Vertex --------------------------------------------------------------------------------------------------

class FakeGoogle:
    def __init__(self) -> None:
        self.token_requests: list[dict[str, str]] = []
        self.calls: list[httpx.Request] = []

    def handler(self, request: httpx.Request) -> httpx.Response:
        if request.url.host == "oauth2.googleapis.com":
            form = dict(httpx.QueryParams(request.content.decode()))
            self.token_requests.append(form)
            return httpx.Response(200, json={"access_token": f"test-access-token-{len(self.token_requests)}", "expires_in": 3600,
                                             "token_type": "Bearer"})
        self.calls.append(request)
        return httpx.Response(200, json={
            "candidates": [{"content": {"role": "model", "parts": [{"text": "{\"ok\": "}, {"text": "true}"}]}}],
            "usageMetadata": {"promptTokenCount": 21, "candidatesTokenCount": 4},
        })


def vertex(fake: FakeGoogle, endpoint: str | None = "europe-west4", key: str = SERVICE_ACCOUNT) -> LiveProvider:
    return LiveProvider(provider="vertex", model="gemini-test", endpoint=endpoint, api_key=SecretStr(key),
                        timeout_seconds=5, transport=httpx.MockTransport(fake.handler))


def test_vertex_signs_a_jwt_for_an_access_token_and_calls_generate_content() -> None:
    google.clear_cache()
    fake = FakeGoogle()
    result = vertex(fake).complete(REQUEST)

    assert json.loads(result.content) == {"ok": True}
    assert (result.input_tokens, result.output_tokens) == (21, 4)
    form = fake.token_requests[0]
    assert form["grant_type"] == "urn:ietf:params:oauth:grant-type:jwt-bearer"
    header_b64, claims_b64, signature_b64 = form["assertion"].split(".")
    header = json.loads(_b64(header_b64))
    claims = json.loads(_b64(claims_b64))
    assert header == {"alg": "RS256", "typ": "JWT", "kid": "test-key-id"}
    assert claims["iss"] == "hauntops@test-project.iam.gserviceaccount.com"
    assert claims["aud"] == "https://oauth2.googleapis.com/token"
    assert claims["scope"] == "https://www.googleapis.com/auth/cloud-platform"
    assert claims["exp"] - claims["iat"] == 3600
    PRIVATE_KEY.public_key().verify(_b64(signature_b64), f"{header_b64}.{claims_b64}".encode(), padding.PKCS1v15(), hashes.SHA256())

    call = fake.calls[0]
    assert str(call.url) == ("https://europe-west4-aiplatform.googleapis.com/v1/projects/test-project/locations/europe-west4"
                             "/publishers/google/models/gemini-test:generateContent")
    assert call.headers["authorization"] == "Bearer test-access-token-1"
    body = json.loads(call.content)
    assert body["systemInstruction"] == {"parts": [{"text": "sys"}]}
    assert body["contents"] == [{"role": "user", "parts": [{"text": "usr"}]}]
    assert body["generationConfig"] == {"temperature": 0, "maxOutputTokens": 100, "responseMimeType": "application/json"}


def test_vertex_reuses_the_access_token_until_it_nearly_expires() -> None:
    google.clear_cache()
    fake = FakeGoogle()
    provider = vertex(fake)
    provider.complete(REQUEST)
    provider.complete(REQUEST)
    assert len(fake.token_requests) == 1
    assert len(fake.calls) == 2


def test_vertex_defaults_to_us_central1() -> None:
    google.clear_cache()
    fake = FakeGoogle()
    vertex(fake, endpoint=None).complete(REQUEST)
    assert fake.calls[0].url.host == "us-central1-aiplatform.googleapis.com"


@pytest.mark.parametrize("key", ["not json", json.dumps({"type": "service_account", "project_id": "p"}),
                                 json.dumps({**json.loads(SERVICE_ACCOUNT), "private_key": "-----BEGIN PRIVATE KEY-----\nbroken"})])
def test_a_bad_service_account_is_a_configuration_error_without_the_key(key: str) -> None:
    google.clear_cache()
    with pytest.raises(ModelUnavailable) as caught:
        vertex(FakeGoogle(), key=key).complete(REQUEST)
    assert "service account" in str(caught.value)
    assert "PRIVATE KEY" not in str(caught.value)


def test_a_refused_token_request_is_a_model_error() -> None:
    google.clear_cache()

    def handler(request: httpx.Request) -> httpx.Response:
        return httpx.Response(400, json={"error": "invalid_grant"})

    provider = LiveProvider(provider="vertex", model="m", endpoint=None, api_key=SecretStr(SERVICE_ACCOUNT), timeout_seconds=5,
                            transport=httpx.MockTransport(handler))
    with pytest.raises(ModelUnavailable, match="access token"):
        provider.complete(REQUEST)


def test_a_service_account_whose_token_uri_is_not_a_valid_address_is_refused() -> None:
    from hauntops_worker.models.google import parse_account
    bad = json.dumps({"project_id": "p", "client_email": "e@test", "private_key": "k", "token_uri": "https://[::1/token"})
    with pytest.raises(ModelUnavailable, match="token_uri"):
        parse_account(bad)


def test_token_counts_beyond_what_usage_records_hold_are_unknown() -> None:
    from hauntops_worker.models.provider import _count
    assert _count(2_147_483_647) == 2_147_483_647
    assert _count(2_147_483_648) is None
