"""
Model provider interface with two implementations:

- ReplayProvider (default): returns output from a stored recording of a real model run. It never calls a
  model and never invents output. If no recording matches the request, it raises ModelUnavailable.
- LiveProvider: calls an OpenAI-compatible, Anthropic or Azure OpenAI endpoint (see the class).

RecordingProvider wraps LiveProvider and saves each call as a recording, which is the only way
recordings are created. That guarantees a recording matches exactly what the worker sends.
"""

from __future__ import annotations

import hashlib
import json
import re
import uuid
from datetime import UTC, datetime
from pathlib import Path
from typing import Any, Literal, Protocol
from urllib.parse import quote

import httpx
from pydantic import BaseModel, ConfigDict, SecretStr


class ModelRequest(BaseModel):
    model_config = ConfigDict(frozen=True)

    agent: str
    system: str
    user: str
    output_schema: dict[str, Any]
    max_output_tokens: int


class ModelResult(BaseModel):
    content: str
    provider: str
    model: str
    origin: Literal["Live", "Recorded"]
    recording_id: str | None = None


class ModelUnavailable(Exception):
    """No model output can be obtained. The message is safe to show to users (it never contains secrets)."""


class ModelProvider(Protocol):
    def complete(self, request: ModelRequest) -> ModelResult: ...


class UnavailableProvider:
    """Used when live mode is misconfigured: every agent reports the configuration problem instead of guessing."""

    def __init__(self, reason: str) -> None:
        self.reason = reason

    def complete(self, request: ModelRequest) -> ModelResult:
        raise ModelUnavailable(self.reason)


def request_key(request: ModelRequest) -> str:
    """Stable fingerprint of everything that influences the model's answer."""
    canonical = json.dumps(
        {"agent": request.agent, "system": request.system, "user": request.user, "schema": request.output_schema},
        sort_keys=True,
        separators=(",", ":"),
    )
    return hashlib.sha256(canonical.encode("utf-8")).hexdigest()


class Recording(BaseModel):
    """A stored real model run. Only RecordingProvider writes these."""

    model_config = ConfigDict(extra="forbid")

    schemaVersion: Literal[1] = 1
    recordingId: str
    requestKey: str
    agent: str
    provider: str
    model: str
    recordedAt: datetime
    request: dict[str, Any]
    responseContent: str


class ReplayProvider:
    def __init__(self, recordings_dir: Path) -> None:
        self._by_key: dict[str, Recording] = {}
        if recordings_dir.is_dir():
            for path in sorted(recordings_dir.glob("*.json")):
                recording = Recording.model_validate_json(path.read_text(encoding="utf-8"))
                self._by_key[recording.requestKey] = recording

    @property
    def recording_count(self) -> int:
        return len(self._by_key)

    def complete(self, request: ModelRequest) -> ModelResult:
        key = request_key(request)
        recording = self._by_key.get(key)
        if recording is None:
            raise ModelUnavailable(
                f"No recorded model run matches this {request.agent} input (request key {key[:12]}). "
                "Replay mode never calls a model, so no model output is available. "
                "Record a run in live mode or configure a live model."
            )
        return ModelResult(
            content=recording.responseContent, provider=recording.provider, model=recording.model,
            origin="Recorded", recording_id=recording.recordingId,
        )


OPENAI_COMPATIBLE = "openai-compatible"
ANTHROPIC = "anthropic"
AZURE_OPENAI = "azure-openai"
DEFAULT_OPENAI_ENDPOINT = "https://api.openai.com/v1"
DEFAULT_ANTHROPIC_ENDPOINT = "https://api.anthropic.com"


def provider_kind(provider: str) -> str:
    """The wire protocol for a provider label. Anything not Anthropic or Azure speaks OpenAI-style chat completions."""
    p = provider.strip().lower()
    return p if p in (ANTHROPIC, AZURE_OPENAI) else OPENAI_COMPATIBLE


def strip_fence(content: str) -> str:
    """Models without a JSON mode often wrap the object in a Markdown code fence. The API's tester does the same."""
    text = content.strip()
    if not text.startswith("```"):
        return text
    first = text.find("\n")
    last = text.rfind("```")
    return text[first + 1:last].strip() if 0 < first < last else text


def _retry_options(body: str) -> dict[str, bool] | None:
    """Newer reasoning models refuse max_tokens and a fixed temperature; a second attempt adapts (same rule as the API)."""
    text = body.lower()
    tokens = "max_tokens" in text and ("unsupported" in text or "max_completion_tokens" in text)
    temperature = "temperature" in text and "unsupported" in text
    return {"max_completion_tokens": tokens, "omit_temperature": temperature} if tokens or temperature else None


class LiveProvider:
    """
    Calls a hosted or local model. Three wire protocols, chosen by `kind` (or the provider label):
    OpenAI-compatible chat completions (OpenAI, Gemini, OpenRouter, Ollama, vLLM, LM Studio...), Anthropic's Messages API,
    and Azure OpenAI deployments. A key is optional only for OpenAI-compatible servers other than api.openai.com.
    `source` names where the settings came from, so configuration errors point at the right place.
    """

    def __init__(
        self, *, provider: str, model: str, endpoint: str | None, api_key: SecretStr | None, timeout_seconds: float,
        transport: httpx.BaseTransport | None = None, kind: str | None = None, api_version: str | None = None,
        source: Literal["environment", "settings"] = "environment",
    ) -> None:
        self._kind = kind or provider_kind(provider)
        where = "the model settings (Settings page)" if source == "settings" else "HAUNTOPS_MODEL_NAME"
        key_where = "the model settings (Settings page)" if source == "settings" else "HAUNTOPS_MODEL_API_KEY"
        key = api_key.get_secret_value() if api_key is not None else ""
        if self._kind == ANTHROPIC:
            base = (endpoint or DEFAULT_ANTHROPIC_ENDPOINT).rstrip("/")
        elif self._kind == AZURE_OPENAI:
            base = (endpoint or "").rstrip("/")
            if not base:
                raise ModelUnavailable(f"Azure OpenAI needs the resource URL in {where}.")
            if not api_version:
                raise ModelUnavailable(f"Azure OpenAI needs an API version in {where}.")
        else:
            base = (endpoint or DEFAULT_OPENAI_ENDPOINT).rstrip("/")
        needs_key = self._kind != OPENAI_COMPATIBLE or httpx.URL(base).host == "api.openai.com"
        if needs_key and not key:
            raise ModelUnavailable(f"Live model mode is configured but {key_where} has no API key.")
        if not model:
            raise ModelUnavailable(f"Live model mode is configured but {where} has no model name.")
        self._provider = provider
        self._model = model
        headers: dict[str, str] = {}
        if self._kind == ANTHROPIC:
            self._url = f"{base}/v1/messages"
            headers = {"x-api-key": key, "anthropic-version": "2023-06-01"}
        elif self._kind == AZURE_OPENAI:
            self._url = f"{base}/openai/deployments/{quote(model, safe='')}/chat/completions"
            headers = {"api-key": key}
        else:
            self._url = f"{base}/chat/completions"
            if key:
                headers = {"Authorization": f"Bearer {key}"}
        self._params = {"api-version": api_version or ""} if self._kind == AZURE_OPENAI else {}
        self._client = httpx.Client(timeout=timeout_seconds, transport=transport, headers=headers)

    def _body(self, request: ModelRequest, options: dict[str, bool]) -> dict[str, Any]:
        if self._kind == ANTHROPIC:
            return {"model": self._model, "max_tokens": request.max_output_tokens, "temperature": 0, "system": request.system,
                    "messages": [{"role": "user", "content": request.user}]}
        body: dict[str, Any] = {
            "response_format": {"type": "json_object"},
            "messages": [{"role": "system", "content": request.system}, {"role": "user", "content": request.user}],
        }
        if self._kind != AZURE_OPENAI:
            body["model"] = self._model
        body["max_completion_tokens" if options.get("max_completion_tokens") else "max_tokens"] = request.max_output_tokens
        if not options.get("omit_temperature"):
            body["temperature"] = 0
        return body

    def _post(self, request: ModelRequest, options: dict[str, bool]) -> httpx.Response:
        try:
            return self._client.post(self._url, params=self._params, json=self._body(request, options))
        except httpx.HTTPError as ex:
            raise ModelUnavailable(f"Model endpoint could not be reached ({type(ex).__name__}).") from None

    def complete(self, request: ModelRequest) -> ModelResult:
        response = self._post(request, {})
        if response.status_code == 400 and self._kind != ANTHROPIC and (retry := _retry_options(response.text[:20_000])):
            response = self._post(request, retry)
        if response.status_code != 200:
            raise ModelUnavailable(f"Model endpoint returned HTTP {response.status_code}.")
        try:
            data = response.json()
            if self._kind == ANTHROPIC:
                content = "".join(b.get("text", "") for b in data["content"] if isinstance(b, dict) and b.get("type") == "text")
                if not content:
                    raise KeyError("text")
            else:
                content = data["choices"][0]["message"]["content"]
        except (ValueError, KeyError, IndexError, TypeError):
            raise ModelUnavailable("Model endpoint returned a response without message content.") from None
        if not isinstance(content, str):
            raise ModelUnavailable("Model endpoint returned non-text message content.")
        return ModelResult(content=strip_fence(content), provider=self._provider, model=self._model, origin="Live")


class RecordingProvider:
    """Calls the live provider and saves each successful call as a replayable recording."""

    def __init__(self, live: LiveProvider, recordings_dir: Path) -> None:
        self._live = live
        self._dir = recordings_dir

    def complete(self, request: ModelRequest) -> ModelResult:
        result = self._live.complete(request)
        recording = Recording(
            recordingId=str(uuid.uuid4()), requestKey=request_key(request), agent=request.agent,
            provider=result.provider, model=result.model, recordedAt=datetime.now(UTC),
            request=request.model_dump(), responseContent=result.content,
        )
        self._dir.mkdir(parents=True, exist_ok=True)
        safe_agent = re.sub(r"[^a-z0-9_-]", "_", request.agent.lower())
        path = self._dir / f"{safe_agent}-{recording.requestKey[:16]}.json"
        path.write_text(recording.model_dump_json(indent=2), encoding="utf-8")
        return result
