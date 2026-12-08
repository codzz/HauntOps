"""
GitHub adapter against a fake GitHub API. The fake serves a demo fixture repository (DEMO DATA) in GitHub's formats,
so the adapter is checked against real git history without network access. Tokens here are test values only.
"""

from __future__ import annotations

import base64
import io
import json
import tarfile
import uuid
from datetime import UTC, datetime
from pathlib import Path
from typing import Any

import httpx
import psycopg
import pytest
from pydantic import SecretStr

from hauntops_worker.config import Settings
from hauntops_worker.discovery import discover
from hauntops_worker.repos import GitHubRepository, LocalGitRepository, RepositoryUnavailable, open_repository
from hauntops_worker.secrets import SecretUnavailable, integration_secret, protect, unprotect

from .conftest import FIXTURE_HEADS, REPO, one
from .test_code_investigator import investigate_fixture

TOKEN = "test-token-not-real-0001"
OWNER, NAME = "example-org", "inventory"
URL = f"https://github.com/{OWNER}/{NAME}"


class FakeGitHub:
    def __init__(self, local: LocalGitRepository, *, redirect_host: str = "codeload.github.com", status: int = 200,
                 public: bool = False) -> None:
        self.local = local
        self.public = public  # a public repository answers requests without a token
        self.redirect_host = redirect_host
        self.status = status
        self.requests: list[httpx.Request] = []

    def tarball(self, sha: str) -> bytes:
        with tarfile.open(fileobj=io.BytesIO(self.local.archive(sha, 50_000_000)), mode="r:gz") as source:
            members = [(m, source.extractfile(m).read()) for m in source.getmembers() if m.isfile()]  # type: ignore[union-attr]
        out = io.BytesIO()
        with tarfile.open(fileobj=out, mode="w:gz") as tar:
            for m, data in members:
                info = tarfile.TarInfo(f"{OWNER}-{NAME}-{sha[:7]}/{m.name}")
                info.size = len(data)
                tar.addfile(info, io.BytesIO(data))
            link = tarfile.TarInfo(f"{OWNER}-{NAME}-{sha[:7]}/escape")
            link.type, link.linkname = tarfile.SYMTYPE, "/etc/passwd"
            tar.addfile(link)
        return out.getvalue()

    def handler(self, request: httpx.Request) -> httpx.Response:
        self.requests.append(request)
        url = request.url
        if url.host == "codeload.github.com" or url.host == self.redirect_host:
            return httpx.Response(200, content=self.tarball(url.path.rsplit("/", 1)[-1]))
        assert url.host == "api.github.com"
        if self.status != 200:
            return httpx.Response(self.status, headers={"x-ratelimit-remaining": "0", "x-ratelimit-reset": "1"} if self.status == 403 else {})
        auth = request.headers.get("authorization")
        if auth != f"Bearer {TOKEN}" and not (self.public and auth is None):
            return httpx.Response(401)
        prefix = f"/repos/{OWNER}/{NAME}"
        path = url.path.removeprefix(prefix)
        accept = request.headers.get("accept", "")
        if path.startswith("/tarball/"):
            sha = path.rsplit("/", 1)[-1]
            return httpx.Response(302, headers={"location": f"https://{self.redirect_host}/{OWNER}/{NAME}/legacy.tar.gz/{sha}?token=short-lived"})
        if path == "/commits":
            since = url.params.get("since")
            until = url.params.get("until")
            items = self.local.commits(url.params["sha"], datetime.fromisoformat(since) if since else None,
                                       datetime.fromisoformat(until) if until else None, int(url.params["per_page"]))
            return httpx.Response(200, json=[{"sha": c.sha} for c in items])
        if path.startswith("/commits/"):
            ref = path.removeprefix("/commits/")
            try:
                sha = self.local.resolve(ref)
            except RepositoryUnavailable:
                return httpx.Response(422)
            if accept == "application/vnd.github.sha":
                return httpx.Response(200, text=sha)
            if accept == "application/vnd.github.diff":
                return httpx.Response(200, text=self.local.diff(sha, 1_000_000)[0])
            c = self.local.commits(sha, None, None, 1)[0]
            return httpx.Response(200, json={
                "sha": c.sha, "parents": [{"sha": p} for p in c.parents],
                "commit": {"message": c.subject + "\n\nbody", "author": {"name": c.author_name, "date": c.authored_at.isoformat()},
                           "committer": {"date": c.committed_at.isoformat()}},
                "files": [{"filename": f} for f in c.files_changed],
            })
        return httpx.Response(404)


def github(repos_root: Path, **kwargs: Any) -> tuple[GitHubRepository, FakeGitHub]:
    fake = FakeGitHub(LocalGitRepository(repos_root, "inventory-service"), **kwargs)
    return GitHubRepository(URL, SecretStr(TOKEN), transport=httpx.MockTransport(fake.handler)), fake


def test_the_adapter_reads_the_same_history_and_files_as_git(repos_root: Path) -> None:
    repo, fake = github(repos_root)
    local = LocalGitRepository(repos_root, "inventory-service")
    head = repo.resolve("main")
    assert head == FIXTURE_HEADS["inventory-service"]
    assert [c.sha for c in repo.commits("main", None, None, 10)] == [c.sha for c in local.commits("main", None, None, 10)]
    assert repo.commits("main", None, None, 10)[0].files_changed == local.commits("main", None, None, 10)[0].files_changed
    tree = repo.list_files(head, 1000)
    assert sorted(f.path for f in tree.files) == sorted(f.path for f in local.list_files(head, 1000).files)  # the symlink is skipped
    assert repo.read_file(head, "pyproject.toml", 10_000) == local.read_file(head, "pyproject.toml", 10_000)
    assert repo.diff(head, 200_000)[0] == local.diff(head, 200_000)[0]
    assert discover(repo, "main").model_dump()["languages"] == discover(local, "main").model_dump()["languages"]
    # The tarball is downloaded once per commit, and the token never goes to the download host.
    downloads = [r for r in fake.requests if r.url.host == "codeload.github.com"]
    assert len(downloads) == 1 and "authorization" not in downloads[0].headers
    assert all(r.headers.get("authorization") == f"Bearer {TOKEN}" for r in fake.requests if r.url.host == "api.github.com")


def test_redirects_to_other_hosts_are_not_followed(repos_root: Path) -> None:
    repo, fake = github(repos_root, redirect_host="evil.example.test")
    with pytest.raises(RepositoryUnavailable, match="not followed"):
        repo.list_files("main", 100)
    assert not any(r.url.host == "evil.example.test" for r in fake.requests)


@pytest.mark.parametrize("status, message", [(401, "rejected the token"), (403, "rate limit"), (404, "cannot see it")])
def test_provider_errors_are_reported_plainly(repos_root: Path, status: int, message: str) -> None:
    repo, _ = github(repos_root, status=status)
    with pytest.raises(RepositoryUnavailable, match=message) as info:
        repo.resolve("main")
    assert TOKEN not in str(info.value)


def test_secrets_match_the_api_format() -> None:
    vector = json.loads((REPO / "testdata" / "secret-protector-v1.json").read_text(encoding="utf-8"))
    key = base64.b64decode(vector["key"])
    assert unprotect(key, vector["protected"], vector["associatedData"]) == vector["plaintext"]
    with pytest.raises(SecretUnavailable, match="cannot be decrypted"):
        unprotect(key, vector["protected"], "integration:other-row:GitHub")
    with pytest.raises(SecretUnavailable, match="cannot be decrypted"):
        unprotect(bytes(32), vector["protected"], vector["associatedData"])


def add_github_integration(conn: psycopg.Connection[Any], project_id: uuid.UUID, key: bytes) -> None:
    integration = uuid.uuid4()
    with conn.transaction():
        conn.execute(
            """INSERT INTO integrations (id, project_id, kind, config, secret_ciphertext, secret_hint, status, created_at, updated_at)
               VALUES (%s, %s, 'GitHub', %s::jsonb, %s, '••••0001', 'Connected', now(), now())""",
            (integration, project_id, json.dumps({"repository": f"{OWNER}/{NAME}"}),
             protect(key, TOKEN, f"integration:{integration}:GitHub")))


def test_an_investigation_reads_a_github_repository_with_the_stored_credential(
    conn: psycopg.Connection[Any], settings: Settings, repos_root: Path, monkeypatch: Any,
) -> None:
    key = bytes(range(32))
    fake = FakeGitHub(LocalGitRepository(repos_root, "inventory-service"))
    original = GitHubRepository.__init__

    def init(self: GitHubRepository, url: str, token: SecretStr, api_base: str = "https://api.github.com", transport: Any = None) -> None:
        original(self, url, token, api_base, httpx.MockTransport(fake.handler))

    monkeypatch.setattr(GitHubRepository, "__init__", init)
    configured = Settings.model_validate({**settings.model_dump(), "database_url": settings.database_url.get_secret_value(),
                                          "encryption_key": base64.b64encode(key).decode()})

    import tests.test_code_investigator as code_tests

    original_seed = code_tests.seed_job

    def seed_github(conn_: psycopg.Connection[Any], **kwargs: Any) -> dict[str, Any]:
        ids = original_seed(conn_, **kwargs)
        add_github_integration(conn_, ids["project"], key)
        return ids

    monkeypatch.setattr(code_tests, "seed_job", seed_github)
    # investigate_fixture points the project at local:<fixture>; switch it to the GitHub URL before the job runs.
    original_insert = code_tests.insert_logs

    def insert_and_switch(conn_: psycopg.Connection[Any], project_id: uuid.UUID, records: list[dict[str, Any]], origin: str = "Demo") -> None:
        with conn_.transaction():
            conn_.execute("UPDATE projects SET repository_kind = 'GitHub', repository_url = %s WHERE id = %s", (URL, project_id))
        original_insert(conn_, project_id, records, origin)

    monkeypatch.setattr(code_tests, "insert_logs", insert_and_switch)
    result = investigate_fixture(conn, configured, repos_root, "inventory-service", datetime(2026, 2, 6, 14, 30, tzinfo=UTC),
                                 "2026-02-06T14:00:00", "2026-02-06T15:00:00")
    output = result["run"]["output"]
    assert result["run"]["status"] == "Completed"
    assert output["repository"]["name"] == f"github:{OWNER}/{NAME}"
    assert output["suspects"][0]["qualifiedName"] == "inventory.reservations.reserve"
    # The decrypted token appears nowhere in stored outputs or events.
    with conn.transaction(), conn.cursor() as cur:
        cur.execute("SELECT output::text AS t FROM agent_runs WHERE investigation_id = %s", (result["ids"]["investigation"],))
        stored = " ".join(r["t"] for r in cur.fetchall())
        cur.execute("SELECT payload::text AS t FROM incident_events WHERE investigation_id = %s", (result["ids"]["investigation"],))
        stored += " ".join(r["t"] for r in cur.fetchall())
    assert TOKEN not in stored


def test_without_the_integration_or_key_the_reason_is_reported(conn: psycopg.Connection[Any]) -> None:
    project = uuid.uuid4()
    with conn.transaction():
        conn.execute("INSERT INTO projects (id, name, default_branch, origin, created_at) VALUES (%s, 'gh test', 'main', 'Live', now())", (project,))
    with pytest.raises(SecretUnavailable, match="not set up for this project"):
        integration_secret(conn, project, "GitHub", bytes(32))
    add_github_integration(conn, project, bytes(range(32)))
    with pytest.raises(SecretUnavailable, match="HAUNTOPS_ENCRYPTION_KEY is not set"):
        integration_secret(conn, project, "GitHub", None)
    with pytest.raises(RepositoryUnavailable, match="cannot be decrypted"):
        open_repository("GitHub", URL, None, lambda kind: integration_secret(conn, project, kind, bytes(32))[0])
    assert one(conn, "SELECT count(*) AS n FROM integrations WHERE project_id = %s", project)["n"] == 1


# ---- Public repositories without a token (no GitHub integration configured) -------------------------------------------

def anonymous(repos_root: Path, **kwargs: Any) -> tuple[GitHubRepository, FakeGitHub]:
    fake = FakeGitHub(LocalGitRepository(repos_root, "inventory-service"), **kwargs)
    return GitHubRepository(URL, None, transport=httpx.MockTransport(fake.handler)), fake


def test_a_public_repository_is_read_without_a_token(repos_root: Path) -> None:
    repo, fake = anonymous(repos_root, public=True)
    head = repo.resolve("main")
    assert head
    assert fake.requests and all("authorization" not in r.headers for r in fake.requests)


def test_without_a_token_a_missing_or_private_repository_asks_for_a_token(repos_root: Path) -> None:
    repo, _ = anonymous(repos_root, status=404)
    with pytest.raises(RepositoryUnavailable, match="If the repository is private, add a read-only token"):
        repo.resolve("main")


def test_open_repository_reads_anonymously_only_when_no_token_is_stored(conn: psycopg.Connection[Any]) -> None:
    project = uuid.uuid4()
    with conn.transaction():
        conn.execute("INSERT INTO projects (id, name, default_branch, origin, created_at) VALUES (%s, 'gh anon', 'main', 'Live', now())", (project,))
    # No integration: an anonymous adapter, not an error.
    repo = open_repository("GitHub", URL, None, lambda kind: integration_secret(conn, project, kind, bytes(32))[0])
    assert isinstance(repo, GitHubRepository)
    # A stored token that cannot be read is still an error: no silent fallback to anonymous access.
    add_github_integration(conn, project, bytes(range(32)))
    with pytest.raises(RepositoryUnavailable, match="cannot be decrypted"):
        open_repository("GitHub", URL, None, lambda kind: integration_secret(conn, project, kind, bytes(32))[0])


def test_discovery_of_a_public_repository_uses_few_api_requests(repos_root: Path) -> None:
    # Without a token GitHub allows 60 API requests an hour: discovery must not spend one per manifest it reads, or the
    # next investigation cannot read the repository at all.
    repo, fake = anonymous(repos_root, public=True)
    discover(repo, "main")
    api = [r for r in fake.requests if r.url.host == "api.github.com"]
    assert len(api) <= 2, [str(r.url) for r in api]  # resolve the branch once, then one tarball redirect


def test_a_full_commit_id_is_not_resolved_again(repos_root: Path) -> None:
    repo, fake = anonymous(repos_root, public=True)
    head = repo.resolve("main")
    before = len(fake.requests)
    repo.read_files(head, ["pyproject.toml"], 10_000)
    repo.list_files(head, 1000)
    repo.archive(head, 50_000_000)
    calls = [str(r.url) for r in fake.requests[before:] if r.url.host == "api.github.com" and "/commits/" in r.url.path]
    assert calls == []
