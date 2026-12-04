"""Client for the test sandbox (services/sandbox). Requests and results follow the sandbox-run contracts."""

from __future__ import annotations

import base64
import uuid
from dataclasses import dataclass
from typing import Any

import httpx
from pydantic import ValidationError

from hauntops_worker.contracts.generated.sandbox_run_request_schema import SandboxRunRequest
from hauntops_worker.contracts.generated.sandbox_run_result_schema import SandboxRunResult


@dataclass(frozen=True)
class TestCounts:
    passed: int
    failed: int
    skipped: int
    total: int


@dataclass(frozen=True)
class SandboxResult:
    """A validated sandbox result with plain Python values."""

    run_id: uuid.UUID
    status: str
    exit_code: int | None
    duration_ms: int
    tests: TestCounts | None
    failed_tests: list[str]
    output_tail: str
    limitations: list[str]


def _plain(value: Any) -> str:
    return str(getattr(value, "root", value))


class SandboxUnreachable(Exception):
    """The sandbox did not answer, or answered with something that is not a valid result. Nothing is known to have run."""


class SandboxClient:
    def __init__(self, base_url: str, timeout_seconds: float, transport: httpx.BaseTransport | None = None) -> None:
        self._client = httpx.Client(base_url=base_url.rstrip("/"), timeout=timeout_seconds, transport=transport)

    def run(self, run_id: uuid.UUID, runner: str, target: str, archive: bytes) -> SandboxResult:
        request = SandboxRunRequest(schemaVersion=1, runId=run_id, runner=runner, target=target,  # type: ignore[arg-type]
                                    archive=base64.b64encode(archive).decode("ascii"))
        try:
            response = self._client.post("/v1/runs", json=request.model_dump(mode="json"))
        except httpx.HTTPError as ex:
            raise SandboxUnreachable(f"The test sandbox could not be reached ({type(ex).__name__}).") from ex
        if response.status_code != 200:
            raise SandboxUnreachable(f"The test sandbox answered HTTP {response.status_code}.")
        try:
            result = SandboxRunResult.model_validate(response.json())
        except (ValueError, ValidationError) as ex:
            raise SandboxUnreachable("The test sandbox returned a result that does not match the contract.") from ex
        if result.runId != run_id and result.status.value != "rejected":
            raise SandboxUnreachable("The test sandbox returned a result for a different run.")
        t = result.tests
        return SandboxResult(
            run_id=result.runId, status=result.status.value, exit_code=result.exitCode, duration_ms=result.durationMs,
            tests=TestCounts(t.passed, t.failed, t.skipped, t.total) if t else None,
            failed_tests=[_plain(x) for x in result.failedTests], output_tail=result.outputTail,
            limitations=[_plain(x) for x in result.limitations])
