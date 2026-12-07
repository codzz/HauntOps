"""
GitLab adapter against a fake GitLab API. The fake serves a demo fixture repository (DEMO DATA) in GitLab's formats, so
the adapter is checked against real git history without network access. Tokens here are test values only.
"""

from __future__ import annotations

import io
import re
import tarfile
from datetime import datetime
from pathlib import Path
from typing import Any
from urllib.parse import unquote

import httpx
import pytest
from pydantic import SecretStr

from hauntops_worker.discovery import discover
from hauntops_worker.repos import LocalGitRepository, RepositoryUnavailable
from hauntops_worker.repos.gitlab import GitLabRepository, parse_gitlab_url

from .conftest import FIXTURE_HEADS

TOKEN = "glpat-test-not-real-0001"
PATH = "example-org/sub/inventory"
URL = f"https://gitlab.com/{PATH}"


def _hunks(diff: str) -> list[dict[str, Any]]:
    """Split a git diff into GitLab's per-file entries."""
    entries = []
    for block in re.split(r"(?m)^diff --git ", diff)[1:]:
        header, _, rest = block.partition("\n@@")
        old = re.search(r"(?m)^--- (?:a/)?(.+)$", header)
        new = re.search(r"(?m)^\+\+\+ (?:b/)?(.+)$", header)
        old_path = old.group(1) if old else ""
        new_path = new.group(1) if new else ""
        entries.append({"old_path": new_path if old_path == "/dev/null" else old_path,
                        "new_path": old_path if new_path == "/dev/null" else new_path,
                        "new_file": old_path == "/dev/null", "deleted_file": new_path == "/dev/null",
                        "diff": ("@@" + rest) if rest else ""})
    return entries


class FakeGitLab:
    def __init__(self, local: LocalGitRepository, *, status: int = 200, public: bool = False) -> None:
        self.local = local
        self.status = status
        self.public = public
        self.requests: list[httpx.Request] = []

    def _commit(self, sha: str) -> dict[str, Any]:
        c = self.local.commits(sha, None, None, 1)[0]
        return {"id": c.sha, "parent_ids": list(c.parents), "author_name": c.author_name, "authored_date": c.authored_at.isoformat(),
                "committed_date": c.committed_at.isoformat(), "title": c.subject}

    def tarball(self, sha: str) -> bytes:
        with tarfile.open(fileobj=io.BytesIO(self.local.archive(sha, 50_000_000)), mode="r:gz") as source:
            members = [(m, source.extractfile(m).read()) for m in source.getmembers() if m.isfile()]  # type: ignore[union-attr]
        out = io.BytesIO()
        with tarfile.open(fileobj=out, mode="w:gz") as tar:
            for m, data in members:
                info = tarfile.TarInfo(f"inventory-{sha}-{sha}/{m.name}")
                info.size = len(data)
                tar.addfile(info, io.BytesIO(data))
            link = tarfile.TarInfo(f"inventory-{sha}-{sha}/escape")
            link.type, link.linkname = tarfile.SYMTYPE, "/etc/passwd"
            tar.addfile(link)
        return out.getvalue()

    def handler(self, request: httpx.Request) -> httpx.Response:
        self.requests.append(request)
        url = request.url
        assert url.host == "gitlab.com"
        if self.status != 200:
            return httpx.Response(self.status)
        token = request.headers.get("private-token")
        if token != TOKEN and not (self.public and token is None):
            return httpx.Response(401 if token else 404)
        raw = url.raw_path.decode().split("?")[0]
        prefix = "/api/v4/projects/" + PATH.replace("/", "%2F") + "/repository"
        if not raw.startswith(prefix):
            return httpx.Response(404)
        path = raw.removeprefix(prefix)
        if path == "/archive.tar.gz":
            return httpx.Response(200, content=self.tarball(self.local.resolve(url.params["sha"])))
        if path == "/commits":
            since, until = url.params.get("since"), url.params.get("until")
            items = self.local.commits(url.params["ref_name"], datetime.fromisoformat(since) if since else None,
                                       datetime.fromisoformat(until) if until else None, int(url.params["per_page"]))
            return httpx.Response(200, json=[self._commit(c.sha) for c in items])
        m = re.fullmatch(r"/commits/([^/]+)(/diff)?", path)
        if m:
            try:
                sha = self.local.resolve(unquote(m.group(1)))
            except RepositoryUnavailable:
                return httpx.Response(404)
            if m.group(2):
                return httpx.Response(200, json=_hunks(self.local.diff(sha, 1_000_000)[0]))
            return httpx.Response(200, json=self._commit(sha))
        return httpx.Response(404)


def gitlab(repos_root: Path, token: str | None = TOKEN, **kwargs: Any) -> tuple[GitLabRepository, FakeGitLab]:
    fake = FakeGitLab(LocalGitRepository(repos_root, "inventory-service"), **kwargs)
    return GitLabRepository(URL, SecretStr(token) if token else None, transport=httpx.MockTransport(fake.handler)), fake


def _changes(diff: str) -> list[str]:
    return [line for line in diff.splitlines()
            if line.startswith(("@@", "+", "-", " ")) and not line.startswith(("+++", "---"))]


def test_the_adapter_reads_the_same_history_and_files_as_git(repos_root: Path) -> None:
    repo, fake = gitlab(repos_root)
    local = LocalGitRepository(repos_root, "inventory-service")
    head = repo.resolve("main")
    assert head == FIXTURE_HEADS["inventory-service"]
    assert repo.display_name == f"gitlab:{PATH}"
    assert [c.sha for c in repo.commits("main", None, None, 10)] == [c.sha for c in local.commits("main", None, None, 10)]
    assert repo.commits("main", None, None, 10)[0].files_changed == local.commits("main", None, None, 10)[0].files_changed
    assert repo.commits("main", None, None, 10)[0].parents == local.commits("main", None, None, 10)[0].parents
    tree = repo.list_files(head, 1000)
    assert sorted(f.path for f in tree.files) == sorted(f.path for f in local.list_files(head, 1000).files)  # the symlink is skipped
    assert repo.read_file(head, "pyproject.toml", 10_000) == local.read_file(head, "pyproject.toml", 10_000)
    assert _changes(repo.diff(head, 200_000)[0]) == _changes(local.diff(head, 200_000)[0])
    assert discover(repo, "main").model_dump()["languages"] == discover(local, "main").model_dump()["languages"]
    with tarfile.open(fileobj=io.BytesIO(repo.archive(head, 50_000_000)), mode="r:gz") as tar:
        assert sorted(tar.getnames()) == sorted(f.path for f in tree.files)
    assert len([r for r in fake.requests if r.url.path.endswith("/archive.tar.gz")]) == 1


def test_nested_group_paths_are_url_encoded(repos_root: Path) -> None:
    repo, fake = gitlab(repos_root)
    repo.resolve("main")
    assert "/projects/example-org%2Fsub%2Finventory/" in fake.requests[0].url.raw_path.decode()


def test_public_projects_are_read_without_a_token(repos_root: Path) -> None:
    repo, fake = gitlab(repos_root, token=None, public=True)
    assert repo.resolve("main") == FIXTURE_HEADS["inventory-service"]
    assert all("private-token" not in r.headers for r in fake.requests)


@pytest.mark.parametrize("status, message", [(401, "GitLab refused the token"), (404, "not found or not readable"), (429, "rate limit")])
def test_provider_errors_are_reported_plainly(repos_root: Path, status: int, message: str) -> None:
    repo, _ = gitlab(repos_root, status=status)
    with pytest.raises(RepositoryUnavailable, match=message) as info:
        repo.resolve("main")
    assert TOKEN not in str(info.value)


def test_a_private_project_without_a_token_says_to_add_one(repos_root: Path) -> None:
    repo, _ = gitlab(repos_root, token=None)
    with pytest.raises(RepositoryUnavailable, match="add a read-only token"):
        repo.resolve("main")


def test_private_hosts_are_refused() -> None:
    with pytest.raises(RepositoryUnavailable, match="HAUNTOPS_ALLOW_PRIVATE_HOSTS"):
        GitLabRepository("https://127.0.0.1/g/p", None)


def test_urls_are_parsed_into_server_and_project_path() -> None:
    assert parse_gitlab_url("https://gitlab.com/a/b/c") == ("https://gitlab.com", "a/b/c")
    assert parse_gitlab_url("https://git.example.com:8443/a/b") == ("https://git.example.com:8443", "a/b")
    with pytest.raises(RepositoryUnavailable):
        parse_gitlab_url("https://gitlab.com/only-group")
