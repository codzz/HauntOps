"""The worker's log never holds the address of an outbound request: some carry a credential. Test values only."""

from __future__ import annotations

import logging
from collections.abc import Iterator
from pathlib import Path

import httpx
import pytest
from pydantic import SecretStr

from hauntops_worker.main import configure_logging
from hauntops_worker.models import LiveProvider, ModelRequest
from tests.test_github import github


@pytest.fixture
def worker_log(caplog: pytest.LogCaptureFixture) -> Iterator[pytest.LogCaptureFixture]:
    names = ["", "httpx", "httpcore"]
    before = {n: logging.getLogger(n).level for n in names}
    logging.getLogger().setLevel(logging.INFO)  # what basicConfig does in the worker; pytest already added handlers here
    configure_logging()
    yield caplog
    for name, level in before.items():
        logging.getLogger(name).setLevel(level)


def test_the_download_link_of_a_private_repository_is_not_logged(repos_root: Path, worker_log: pytest.LogCaptureFixture) -> None:
    repo, fake = github(repos_root)
    repo.list_files("main", 100)
    assert any(r.url.params.get("token") == "short-lived" for r in fake.requests)  # GitHub's temporary grant
    assert "short-lived" not in worker_log.text


def test_a_model_endpoint_with_a_login_in_its_address_is_not_logged(worker_log: pytest.LogCaptureFixture) -> None:
    answer = httpx.MockTransport(lambda _: httpx.Response(200, json={"choices": [{"message": {"content": "{}"}}]}))
    model = LiveProvider(provider="local", model="m", endpoint="http://someone:not-a-real-login@models.test/v1", api_key=SecretStr("k"),
                         timeout_seconds=5, transport=answer)
    model.complete(ModelRequest(agent="test", system="s", user="u", output_schema={}, max_output_tokens=10))
    assert "not-a-real-login" not in worker_log.text


def test_the_workers_own_lines_are_still_logged(worker_log: pytest.LogCaptureFixture) -> None:
    logging.getLogger("hauntops.worker").info("still here")
    logging.getLogger("httpx").warning("a real problem")
    logging.getLogger("httpcore").debug("GET /secret")
    assert "still here" in worker_log.text and "a real problem" in worker_log.text and "/secret" not in worker_log.text
