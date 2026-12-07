"""Token counts read from each wire protocol's answer. All keys are test values."""

from __future__ import annotations

from typing import Any

import httpx
from pydantic import SecretStr

from hauntops_worker.models import LiveProvider, ModelRequest

REQUEST = ModelRequest(agent="triage", system="sys", user="usr", output_schema={}, max_output_tokens=100)


def provider(kind: str, reply: dict[str, Any], **extra: Any) -> LiveProvider:
    transport = httpx.MockTransport(lambda _: httpx.Response(200, json=reply))
    defaults: dict[str, Any] = {"endpoint": None, "api_key": SecretStr("test-key"), "timeout_seconds": 5}
    return LiveProvider(provider=kind, model="test-model", transport=transport, **{**defaults, **extra})


def test_openai_style_answers_give_prompt_and_completion_tokens() -> None:
    reply = {"choices": [{"message": {"content": "{}"}}], "usage": {"prompt_tokens": 120, "completion_tokens": 33}}
    result = provider("openai-compatible", reply).complete(REQUEST)
    assert (result.input_tokens, result.output_tokens) == (120, 33)


def test_anthropic_answers_give_input_and_output_tokens() -> None:
    reply = {"content": [{"type": "text", "text": "{}"}], "usage": {"input_tokens": 80, "output_tokens": 12}}
    result = provider("anthropic", reply).complete(REQUEST)
    assert (result.input_tokens, result.output_tokens) == (80, 12)


def test_azure_answers_give_tokens_like_openai() -> None:
    reply = {"choices": [{"message": {"content": "{}"}}], "usage": {"prompt_tokens": 5, "completion_tokens": 6}}
    result = provider("azure-openai", reply, endpoint="https://example.openai.azure.com", api_version="2024-10-21").complete(REQUEST)
    assert (result.input_tokens, result.output_tokens) == (5, 6)


def test_an_answer_without_usage_has_unknown_tokens() -> None:
    result = provider("openai-compatible", {"choices": [{"message": {"content": "{}"}}]}).complete(REQUEST)
    assert (result.input_tokens, result.output_tokens) == (None, None)


def test_nonsense_usage_values_are_unknown_not_errors() -> None:
    reply = {"choices": [{"message": {"content": "{}"}}], "usage": {"prompt_tokens": "lots", "completion_tokens": -4}}
    result = provider("openai-compatible", reply).complete(REQUEST)
    assert (result.input_tokens, result.output_tokens) == (None, None)
