"""
Model provider interface with two implementations:

- ReplayProvider (default): returns output from a stored recording of a real model run. It never calls a
  model and never invents output. If no recording matches the request, it raises ModelUnavailable.
- LiveProvider: calls an OpenAI-compatible chat completions endpoint. Requires an API key.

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


class LiveProvider:
    def __init__(
        self, *, provider: str, model: str, endpoint: str, api_key: SecretStr | None, timeout_seconds: float,
        transport: httpx.BaseTransport | None = None,
    ) -> None:
        if api_key is None or not api_key.get_secret_value():
            raise ModelUnavailable("Live model mode is configured but HAUNTOPS_MODEL_API_KEY is not set.")
        if not model:
            raise ModelUnavailable("Live model mode is configured but HAUNTOPS_MODEL_NAME is not set.")
        self._provider = provider
        self._model = model
        self._url = endpoint.rstrip("/") + "/chat/completions"
        self._client = httpx.Client(
            timeout=timeout_seconds, transport=transport,
            headers={"Authorization": f"Bearer {api_key.get_secret_value()}"},
        )

    def complete(self, request: ModelRequest) -> ModelResult:
        body = {
            "model": self._model,
            "temperature": 0,
            "max_tokens": request.max_output_tokens,
            "response_format": {"type": "json_object"},
            "messages": [
                {"role": "system", "content": request.system},
                {"role": "user", "content": request.user},
            ],
        }
        try:
            response = self._client.post(self._url, json=body)
        except httpx.HTTPError as ex:
            raise ModelUnavailable(f"Model endpoint could not be reached ({type(ex).__name__}).") from None
        if response.status_code != 200:
            raise ModelUnavailable(f"Model endpoint returned HTTP {response.status_code}.")
        try:
            content = response.json()["choices"][0]["message"]["content"]
        except (ValueError, KeyError, IndexError, TypeError):
            raise ModelUnavailable("Model endpoint returned a response without message content.") from None
        if not isinstance(content, str):
            raise ModelUnavailable("Model endpoint returned non-text message content.")
        return ModelResult(content=content, provider=self._provider, model=self._model, origin="Live")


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
