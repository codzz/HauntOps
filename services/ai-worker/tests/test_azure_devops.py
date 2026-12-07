"""
Azure DevOps adapter against a fake Azure DevOps Git API. The fake serves a demo fixture repository (DEMO DATA) in Azure
DevOps' formats, so the adapter is checked against real git history without network access. Tokens are test values only.
"""

from __future__ import annotations

import base64
import io
import re
import tarfile
import zipfile
from datetime import datetime
from pathlib import Path
from typing import Any

import httpx
import pytest
from pydantic import SecretStr

from hauntops_worker.discovery import discover
from hauntops_worker.repos import LocalGitRepository, RepositoryUnavailable
from hauntops_worker.repos.azure_devops import AzureDevOpsRepository

from .conftest import FIXTURE_HEADS

PAT = "azurepattestnotreal0001"
URL = "https://dev.azure.com/example-org/Shop%20Project/_git/inventory%20service"
PREFIX = "/example-org/Shop%20Project/_apis/git/repositories/inventory%20service"


class FakeAzureDevOps:
    def __init__(self, local: LocalGitRepository, *, status: int = 200, public: bool = False) -> None:
        self.local = local
        self.status = status
        self.public = public
        self.requests: list[httpx.Request] = []

    def _commit(self, sha: str, detail: bool) -> dict[str, Any]:
        c = self.local.commits(sha, None, None, 1)[0]
        item: dict[str, Any] = {"commitId": c.sha, "author": {"name": c.author_name, "date": c.authored_at.isoformat()},
                                "committer": {"date": c.committed_at.isoformat()}, "comment": c.subject + "\n\nbody"}
        if detail:
            item["parents"] = list(c.parents)
        return item

    def zipped(self, sha: str) -> bytes:
        with tarfile.open(fileobj=io.BytesIO(self.local.archive(sha, 50_000_000)), mode="r:gz") as source:
            members = [(m.name, source.extractfile(m).read()) for m in source.getmembers() if m.isfile()]  # type: ignore[union-attr]
        out = io.BytesIO()
        with zipfile.ZipFile(out, "w") as archive:
            for name, data in members:
                archive.writestr(name, data)
            link = zipfile.ZipInfo("escape")
            link.external_attr = 0o120777 << 16
            archive.writestr(link, "/etc/passwd")
        return out.getvalue()

    def handler(self, request: httpx.Request) -> httpx.Response:
        self.requests.append(request)
        url = request.url
        assert url.host == "dev.azure.com"
        assert url.params.get("api-version") == "7.1"
        if self.status != 200:
            return httpx.Response(self.status, text="<html>Sign in</html>" if self.status == 203 else "")
        auth = request.headers.get("authorization")
        expected = "Basic " + base64.b64encode(f":{PAT}".encode()).decode()
        if auth != expected and not (self.public and auth is None):
            return httpx.Response(203, text="<html>Sign in</html>")
        raw = url.raw_path.decode().split("?")[0]
        if not raw.startswith(PREFIX):
            return httpx.Response(404)
        path = raw.removeprefix(PREFIX)
        if path == "/items":
            assert url.params["$format"] == "zip" and url.params["recursionLevel"] == "Full"
            return httpx.Response(200, content=self.zipped(self.local.resolve(url.params["versionDescriptor.version"])))
        if path == "/commits":
            ref = url.params["searchCriteria.itemVersion.version"]
            try:
                head = self.local.resolve(ref)
            except RepositoryUnavailable:
                return httpx.Response(404, json={"message": "TF401175: The version descriptor could not be resolved"})
            since, until = url.params.get("searchCriteria.fromDate"), url.params.get("searchCriteria.toDate")
            items = self.local.commits(head, datetime.fromisoformat(since) if since else None,
                                       datetime.fromisoformat(until) if until else None, int(url.params["$top"]))
            return httpx.Response(200, json={"count": len(items), "value": [self._commit(c.sha, False) for c in items]})
        m = re.fullmatch(r"/commits/([0-9a-f]{40})(/changes)?", path)
        if m:
            sha = m.group(1)
            if m.group(2):
                c = self.local.commits(sha, None, None, 1)[0]
                return httpx.Response(200, json={"changes": [{"item": {"path": "/" + f, "gitObjectType": "blob"}, "changeType": "edit"}
                                                             for f in c.files_changed]})
            return httpx.Response(200, json=self._commit(sha, True))
        return httpx.Response(404)


def azure(repos_root: Path, token: str | None = PAT, **kwargs: Any) -> tuple[AzureDevOpsRepository, FakeAzureDevOps]:
    fake = FakeAzureDevOps(LocalGitRepository(repos_root, "inventory-service"), **kwargs)
    return AzureDevOpsRepository(URL, SecretStr(token) if token else None, transport=httpx.MockTransport(fake.handler)), fake


def _edits(diff: str) -> list[str]:
    return [line for line in diff.splitlines() if line.startswith(("+", "-")) and not line.startswith(("+++", "---"))]


def test_the_adapter_reads_the_same_history_and_files_as_git(repos_root: Path) -> None:
    repo, fake = azure(repos_root)
    local = LocalGitRepository(repos_root, "inventory-service")
    head = repo.resolve("main")
    assert head == FIXTURE_HEADS["inventory-service"]
    assert repo.resolve(head[:12]) == head
    assert repo.display_name == "azure:example-org/Shop Project/inventory service"
    ours, theirs = repo.commits("main", None, None, 10), local.commits("main", None, None, 10)
    assert [c.sha for c in ours] == [c.sha for c in theirs]
    assert ours[0].files_changed == theirs[0].files_changed and ours[0].parents == theirs[0].parents
    assert ours[0].subject == theirs[0].subject
    tree = repo.list_files(head, 1000)
    assert sorted(f.path for f in tree.files) == sorted(f.path for f in local.list_files(head, 1000).files)  # the link is skipped
    assert repo.read_file(head, "pyproject.toml", 10_000) == local.read_file(head, "pyproject.toml", 10_000)
    assert _edits(repo.diff(head, 200_000)[0]) == _edits(local.diff(head, 200_000)[0])
    assert discover(repo, "main").model_dump()["languages"] == discover(local, "main").model_dump()["languages"]


def test_archive_is_a_gzip_tar_the_sandbox_can_read(repos_root: Path) -> None:
    repo, _ = azure(repos_root)
    head = repo.resolve("main")
    with tarfile.open(fileobj=io.BytesIO(repo.archive(head, 50_000_000)), mode="r:gz") as tar:
        assert sorted(tar.getnames()) == sorted(f.path for f in repo.list_files(head, 1000).files)


def test_names_with_spaces_are_encoded(repos_root: Path) -> None:
    repo, fake = azure(repos_root)
    repo.resolve("main")
    assert fake.requests[0].url.raw_path.decode().startswith(PREFIX + "/commits")


@pytest.mark.parametrize("status, message", [(203, "sign-in page"), (401, "sign-in page"), (404, "not found"), (403, "Code \\(Read\\)")])
def test_provider_errors_are_reported_plainly(repos_root: Path, status: int, message: str) -> None:
    repo, _ = azure(repos_root, status=status)
    with pytest.raises(RepositoryUnavailable, match=message) as info:
        repo.resolve("main")
    assert PAT not in str(info.value)


def test_a_missing_branch_is_named(repos_root: Path) -> None:
    repo, _ = azure(repos_root)
    with pytest.raises(RepositoryUnavailable, match="no-such-branch"):
        repo.resolve("no-such-branch")


def test_public_projects_are_read_without_a_token(repos_root: Path) -> None:
    repo, fake = azure(repos_root, token=None, public=True)
    assert repo.resolve("main") == FIXTURE_HEADS["inventory-service"]
    assert all("authorization" not in r.headers for r in fake.requests)
