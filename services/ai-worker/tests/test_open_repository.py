"""open_repository picks the adapter for each repository host, with the stored credential and settings. Test values only."""

from __future__ import annotations

import base64
import json
import uuid
from datetime import UTC, datetime
from pathlib import Path
from typing import Any

import httpx
import psycopg
import pytest
from pydantic import SecretStr

from hauntops_worker.config import Settings
from hauntops_worker.repos import GitHubRepository, LocalGitRepository, RepositoryUnavailable, open_repository
from hauntops_worker.repos.azure_devops import AzureDevOpsRepository
from hauntops_worker.repos.gitlab import GitLabRepository
from hauntops_worker.secrets import IntegrationNotConfigured, SecretUnavailable, protect

from .test_github import FakeGitHub
from .test_gitlab import TOKEN as GITLAB_TOKEN
from .test_gitlab import URL as GITLAB_URL
from .test_gitlab import FakeGitLab


def no_credentials(kind: str) -> SecretStr:
    raise IntegrationNotConfigured(f"The {kind} integration is not set up for this project.")


@pytest.mark.parametrize(("kind", "url", "adapter", "name"), [
    ("GitHub", "https://github.com/acme/shop", GitHubRepository, "github:acme/shop"),
    ("GitLab", "https://gitlab.com/acme/sub/shop", GitLabRepository, "gitlab:acme/sub/shop"),
    ("AzureDevOps", "https://dev.azure.com/acme/Shop/_git/web", AzureDevOpsRepository, "azure:acme/Shop/web"),
    ("GitHubEnterprise", "https://8.8.8.8/acme/shop", GitHubRepository, "github:acme/shop"),
])
def test_each_kind_opens_its_adapter(kind: str, url: str, adapter: type, name: str) -> None:
    repo = open_repository(kind, url, None, no_credentials)
    assert isinstance(repo, adapter)
    assert repo.display_name == name


@pytest.mark.parametrize(("kind", "url"), [("GitLab", "https://gitlab.com/acme/shop"), ("AzureDevOps", "https://dev.azure.com/a/p/_git/r"),
                                           ("GitHubEnterprise", "https://8.8.8.8/acme/shop")])
def test_a_stored_token_that_cannot_be_read_is_an_error(kind: str, url: str) -> None:
    def broken(_: str) -> SecretStr:
        raise SecretUnavailable("The stored credential cannot be decrypted with this HAUNTOPS_ENCRYPTION_KEY.")

    with pytest.raises(RepositoryUnavailable, match="cannot be decrypted"):
        open_repository(kind, url, None, broken)


def test_unsupported_hosts_name_the_supported_ones() -> None:
    with pytest.raises(RepositoryUnavailable, match="GitHub, GitHub Enterprise, GitLab and Azure DevOps"):
        open_repository("Unsupported", "https://git.example.com/a/b", None, no_credentials)


def test_github_enterprise_on_a_private_address_is_refused() -> None:
    with pytest.raises(RepositoryUnavailable, match="HAUNTOPS_ALLOW_PRIVATE_HOSTS"):
        open_repository("GitHubEnterprise", "https://127.0.0.1/acme/shop", None, no_credentials)


def _as_github_api(request: httpx.Request) -> httpx.Request:
    """The same request as GitHub's own API would get it, for the fake that serves api.github.com."""
    url = request.url.copy_with(host="api.github.com", path=request.url.path.removeprefix("/api/v3"))
    return httpx.Request(request.method, url, headers=request.headers)


def test_github_enterprise_uses_its_api_base_and_same_host_downloads(repos_root: Path) -> None:
    fake = FakeGitHub(LocalGitRepository(repos_root, "inventory-service"), redirect_host="8.8.8.8")
    seen: list[httpx.Request] = []

    def handler(request: httpx.Request) -> httpx.Response:
        seen.append(request)
        if request.url.path.startswith("/api/v3/"):
            # Answer like GitHub's API, which the fake serves under api.github.com.
            return fake.handler(_as_github_api(request))
        return fake.handler(request)

    repo = GitHubRepository("https://8.8.8.8/example-org/inventory", SecretStr("test-token-not-real-0001"),
                            api_base="https://8.8.8.8/api/v3", transport=httpx.MockTransport(handler))
    assert repo.list_files("main", 1000).files
    assert any(r.url.path.startswith("/api/v3/repos/example-org/inventory/") for r in seen)
    downloads = [r for r in seen if not r.url.path.startswith("/api/v3/")]
    assert downloads and all(r.url.host == "8.8.8.8" for r in downloads)

    other = FakeGitHub(LocalGitRepository(repos_root, "inventory-service"), redirect_host="evil.example.test")

    def elsewhere(request: httpx.Request) -> httpx.Response:
        if request.url.path.startswith("/api/v3/"):
            return other.handler(_as_github_api(request))
        return other.handler(request)

    bad = GitHubRepository("https://8.8.8.8/example-org/inventory", SecretStr("test-token-not-real-0001"),
                           api_base="https://8.8.8.8/api/v3", transport=httpx.MockTransport(elsewhere))
    with pytest.raises(RepositoryUnavailable, match="not followed"):
        bad.list_files("main", 100)


def test_github_enterprise_api_base_comes_from_the_integration_settings() -> None:
    repo = open_repository("GitHubEnterprise", "https://8.8.8.8/acme/shop", None, no_credentials,
                           integration_config=lambda kind: {"apiBase": "https://8.8.4.4/custom/api"} if kind == "GitHub" else {})
    assert repo._api == "https://8.8.4.4/custom/api"  # noqa: SLF001
    assert open_repository("GitHubEnterprise", "https://8.8.8.8/acme/shop", None, no_credentials)._api == "https://8.8.8.8/api/v3"  # noqa: SLF001


def add_gitlab_integration(conn: psycopg.Connection[Any], project_id: uuid.UUID, key: bytes) -> None:
    integration = uuid.uuid4()
    with conn.transaction():
        conn.execute(
            """INSERT INTO integrations (id, project_id, kind, config, secret_ciphertext, secret_hint, status, created_at, updated_at)
               VALUES (%s, %s, 'GitLab', %s::jsonb, %s, '••••0001', 'Connected', now(), now())""",
            (integration, project_id, json.dumps({"repository": "example-org/sub/inventory", "baseUrl": "https://gitlab.com"}),
             protect(key, GITLAB_TOKEN, f"integration:{integration}:GitLab")))


def test_an_investigation_reads_a_gitlab_repository_with_the_stored_credential(
    conn: psycopg.Connection[Any], settings: Settings, repos_root: Path, monkeypatch: Any,
) -> None:
    key = bytes(range(32))
    fake = FakeGitLab(LocalGitRepository(repos_root, "inventory-service"))
    original = GitLabRepository.__init__

    def init(self: GitLabRepository, url: str, token: SecretStr | None, transport: Any = None, allow_private: bool = False) -> None:
        original(self, url, token, httpx.MockTransport(fake.handler), allow_private)

    monkeypatch.setattr(GitLabRepository, "__init__", init)
    configured = Settings.model_validate({**settings.model_dump(), "database_url": settings.database_url.get_secret_value(),
                                          "encryption_key": base64.b64encode(key).decode()})

    import tests.test_code_investigator as code_tests

    original_seed = code_tests.seed_job

    def seed_gitlab(conn_: psycopg.Connection[Any], **kwargs: Any) -> dict[str, Any]:
        ids = original_seed(conn_, **kwargs)
        add_gitlab_integration(conn_, ids["project"], key)
        return ids

    monkeypatch.setattr(code_tests, "seed_job", seed_gitlab)
    original_insert = code_tests.insert_logs

    def insert_and_switch(conn_: psycopg.Connection[Any], project_id: uuid.UUID, records: list[dict[str, Any]], origin: str = "Demo") -> None:
        with conn_.transaction():
            conn_.execute("UPDATE projects SET repository_kind = 'GitLab', repository_url = %s WHERE id = %s", (GITLAB_URL, project_id))
        original_insert(conn_, project_id, records, origin)

    monkeypatch.setattr(code_tests, "insert_logs", insert_and_switch)
    result = code_tests.investigate_fixture(conn, configured, repos_root, "inventory-service", datetime(2026, 2, 6, 14, 30, tzinfo=UTC),
                                            "2026-02-06T14:00:00", "2026-02-06T15:00:00")
    output = result["run"]["output"]
    assert result["run"]["status"] == "Completed"
    assert output["repository"]["name"] == "gitlab:example-org/sub/inventory"
    assert output["suspects"][0]["qualifiedName"] == "inventory.reservations.reserve"
    assert all(r.headers.get("private-token") == GITLAB_TOKEN for r in fake.requests)


def test_a_gitlab_token_saved_for_another_server_is_not_used() -> None:
    def token(kind: str) -> SecretStr:
        return SecretStr("glpat-test-not-real-0002")

    with pytest.raises(RepositoryUnavailable, match="saved for https://gitlab.com"):
        open_repository("GitLab", "https://8.8.8.8/acme/shop", None, token,
                        integration_config=lambda kind: {"baseUrl": "https://gitlab.com", "repository": "acme/shop"})
    # The same server is fine.
    repo = open_repository("GitLab", "https://gitlab.com/acme/shop", None, token,
                           integration_config=lambda kind: {"baseUrl": "https://gitlab.com", "repository": "acme/shop"})
    assert repo.display_name == "gitlab:acme/shop"
