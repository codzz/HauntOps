"""
Read-only Azure DevOps adapter (Git REST API, api-version 7.1), for dev.azure.com repositories.

- Files come from one zip of the whole tree per commit (`items?recursionLevel=Full&$format=zip`), kept in memory (at most
  two commits, 50 MB each). The sandbox gets the same files repacked as a gzip tar.
- History comes from `commits`; parents from each commit and changed files from `commits/{id}/changes`. Azure DevOps has no
  unified diff endpoint, so the diff is built from the changed files' contents at the commit and its first parent.
- The personal access token is held as SecretStr, sent only to dev.azure.com as Basic auth, and never logged or put in an
  error. Azure DevOps answers a missing or wrong token with a sign-in page (HTTP 203), which is reported as such.
"""

from __future__ import annotations

import base64
import difflib
import re
from datetime import datetime
from urllib.parse import quote, unquote, urlsplit

import httpx
from pydantic import SecretStr

from hauntops_worker.repos.archive import (
    MAX_ARCHIVE_BYTES,
    TreeCache,
    file_tree,
    pack_tar,
    read_capped,
    texts,
    unpack_zip,
)
from hauntops_worker.repos.base import CommitInfo, FileTree, RepositoryUnavailable, check_ref

_TIMEOUT = httpx.Timeout(30.0, connect=10.0)
_API = "7.1"
_SHA = re.compile(r"^[0-9a-f]{7,64}$")


def parse_azure_url(url: str) -> tuple[str, str, str]:
    """(organization, project, repository), unescaped, of a stored https://dev.azure.com/{org}/{project}/_git/{repo} URL."""
    parts = urlsplit(url.strip())
    segments = [unquote(s) for s in parts.path.split("/") if s]
    if parts.scheme != "https" or parts.hostname != "dev.azure.com" or len(segments) != 4 or segments[2] != "_git":
        raise RepositoryUnavailable("The repository URL is not an Azure DevOps repository (https://dev.azure.com/<org>/<project>/_git/<repo>).")
    return segments[0], segments[1], segments[3]


class AzureDevOpsRepository:
    def __init__(self, url: str, token: SecretStr | None, transport: httpx.BaseTransport | None = None) -> None:
        self._org, self._project, self._repo = parse_azure_url(url)
        self._token = token
        self._base = (f"https://dev.azure.com/{quote(self._org, safe='')}/{quote(self._project, safe='')}"
                      f"/_apis/git/repositories/{quote(self._repo, safe='')}")
        self._client = httpx.Client(timeout=_TIMEOUT, follow_redirects=False, transport=transport,
                                    headers={"User-Agent": "HauntOps/0.1 (+self-hosted)"})
        self._trees = TreeCache(self._download)
        self._resolved: dict[str, str] = {}

    @property
    def display_name(self) -> str:
        return f"azure:{self._org}/{self._project}/{self._repo}"

    # ---- HTTP ---------------------------------------------------------------------------------------------------

    def _get(self, path: str, params: dict[str, str], max_bytes: int = 5_000_000) -> tuple[httpx.Response, bytes, bool]:
        headers = {"Accept": "application/json"}
        if self._token is not None:
            headers["Authorization"] = "Basic " + base64.b64encode(f":{self._token.get_secret_value()}".encode()).decode()
        try:
            with self._client.stream("GET", f"{self._base}{path}", headers=headers, params={**params, "api-version": _API}) as response:
                body, truncated = read_capped(response, max_bytes)
        except httpx.HTTPError as ex:
            raise RepositoryUnavailable(f"Azure DevOps could not be reached ({type(ex).__name__}).") from None
        return response, body, truncated

    def _check(self, response: httpx.Response, what: str) -> None:
        status = response.status_code
        if status == 200:
            return
        if status in (203, 302, 401):
            if self._token is None:
                raise RepositoryUnavailable("Azure DevOps sent a sign-in page: the project is not public. Add a personal access token "
                                            "with Code (Read) on the Integrations page.")
            raise RepositoryUnavailable("Azure DevOps sent a sign-in page instead of the repository: the token is missing, wrong or "
                                        "expired. Save a new one on the Integrations page.")
        if status == 403:
            raise RepositoryUnavailable("Azure DevOps refused the request (HTTP 403): the token needs Code (Read).")
        if status == 404:
            raise RepositoryUnavailable(f"Azure DevOps: {what} was not found in {self._project}/{self._repo}, or the token cannot see it.")
        if status == 429:
            raise RepositoryUnavailable("Azure DevOps is rate limiting requests for now; the next investigation can try again.")
        raise RepositoryUnavailable(f"Azure DevOps answered HTTP {status} for {what}.")

    def _json(self, path: str, what: str, params: dict[str, str]) -> dict[str, object]:
        response, body, truncated = self._get(path, params)
        self._check(response, what)
        if truncated:
            raise RepositoryUnavailable(f"Azure DevOps' answer for {what} was larger than expected.")
        try:
            data = httpx.Response(200, content=body).json()
        except ValueError:
            raise RepositoryUnavailable(f"Azure DevOps' answer for {what} was not JSON.") from None
        if not isinstance(data, dict):
            raise RepositoryUnavailable(f"Azure DevOps' answer for {what} had an unexpected shape.")
        return data

    def _commit_list(self, ref: str, version_type: str, top: int, since: datetime | None = None,
                     until: datetime | None = None) -> list[dict[str, object]]:
        params = {"searchCriteria.itemVersion.version": ref, "searchCriteria.itemVersion.versionType": version_type, "$top": str(top)}
        if since is not None:
            params["searchCriteria.fromDate"] = since.isoformat()
        if until is not None:
            params["searchCriteria.toDate"] = until.isoformat()
        value = self._json("/commits", f"commit or branch '{ref}'", params).get("value", [])
        return [v for v in value if isinstance(v, dict)] if isinstance(value, list) else []

    # ---- adapter --------------------------------------------------------------------------------------------------

    def resolve(self, ref: str) -> str:
        check_ref(ref)
        if ref in self._resolved:
            return self._resolved[ref]
        items: list[dict[str, object]] = []
        for version_type in (("commit", "branch") if _SHA.fullmatch(ref) else ("branch", "tag")):
            try:
                items = self._commit_list(ref, version_type, 1)
            except RepositoryUnavailable as ex:
                if "was not found" not in str(ex):
                    raise
                continue
            if items:
                break
        sha = str(items[0].get("commitId", "")) if items else ""
        if not re.fullmatch(r"[0-9a-f]{40,64}", sha):
            raise RepositoryUnavailable(f"Azure DevOps: commit, branch or tag '{ref}' not found in {self._project}/{self._repo}, "
                                        "or the token cannot see the repository.")
        self._resolved[ref] = sha
        return sha

    def _download(self, sha: str) -> dict[str, bytes]:
        response, data, truncated = self._get("/items", {
            "scopePath": "/", "recursionLevel": "Full", "versionDescriptor.version": sha,
            "versionDescriptor.versionType": "commit", "$format": "zip"}, max_bytes=MAX_ARCHIVE_BYTES)
        self._check(response, f"commit {sha[:10]}")
        if truncated:
            raise RepositoryUnavailable(f"The repository at {sha[:10]} is larger than {MAX_ARCHIVE_BYTES // (1024 * 1024)} MB compressed.")
        return unpack_zip(data)

    def list_files(self, commit: str, max_files: int) -> FileTree:
        sha = self.resolve(commit)
        return file_tree(sha, self._trees.get(sha), max_files)

    def read_file(self, commit: str, path: str, max_bytes: int) -> str | None:
        return self.read_files(commit, [path], max_bytes)[path]

    def read_files(self, commit: str, paths: list[str], max_bytes: int) -> dict[str, str | None]:
        return texts(self._trees.get(self.resolve(commit)), paths, max_bytes)

    def archive(self, commit: str, max_bytes: int) -> bytes:
        return pack_tar(self._trees.get(self.resolve(commit)), max_bytes)

    def _parents(self, sha: str) -> tuple[str, ...]:
        parents = self._json(f"/commits/{sha}", f"commit {sha[:10]}", {}).get("parents", [])
        return tuple(str(p) for p in parents) if isinstance(parents, list) else ()

    def _changed(self, sha: str) -> list[str]:
        changes = self._json(f"/commits/{sha}/changes", f"the changes of {sha[:10]}", {}).get("changes", [])
        paths = []
        for change in changes if isinstance(changes, list) else []:
            item = change.get("item", {}) if isinstance(change, dict) else {}
            if isinstance(item, dict) and item.get("gitObjectType", "blob") == "blob" and isinstance(item.get("path"), str):
                paths.append(item["path"].lstrip("/"))
        return sorted(set(paths))

    def commits(self, ref: str, since: datetime | None, until: datetime | None, limit: int) -> list[CommitInfo]:
        sha = self.resolve(ref)
        result: list[CommitInfo] = []
        for item in self._commit_list(sha, "commit", max(1, min(limit, 100)), since, until)[:limit]:
            commit_id = str(item["commitId"])
            raw_author, raw_committer = item.get("author"), item.get("committer")
            author = raw_author if isinstance(raw_author, dict) else {}
            committer = raw_committer if isinstance(raw_committer, dict) else {}
            comment = str(item.get("comment", ""))
            result.append(CommitInfo(
                sha=commit_id, parents=self._parents(commit_id), author_name=str(author.get("name", "")),
                authored_at=datetime.fromisoformat(str(author["date"])), committed_at=datetime.fromisoformat(str(committer["date"])),
                subject=comment.splitlines()[0] if comment else "", files_changed=tuple(self._changed(commit_id)),
            ))
        return result

    def diff(self, commit: str, max_bytes: int) -> tuple[str, bool]:
        sha = self.resolve(commit)
        parents = self._parents(sha)
        after = self._trees.get(sha)
        before = self._trees.get(parents[0]) if parents else {}
        parts: list[str] = []
        for path in self._changed(sha):
            old, new = before.get(path), after.get(path)
            if (old is not None and b"\0" in old[:8000]) or (new is not None and b"\0" in new[:8000]):
                parts.append(f"diff --git a/{path} b/{path}\nBinary files differ\n")
                continue
            old_lines = old.decode("utf-8", "replace").splitlines(keepends=True) if old is not None else []
            new_lines = new.decode("utf-8", "replace").splitlines(keepends=True) if new is not None else []
            body = "".join(line if line.endswith("\n") else line + "\n\\ No newline at end of file\n" for line in
                           difflib.unified_diff(old_lines, new_lines, "/dev/null" if old is None else f"a/{path}",
                                                "/dev/null" if new is None else f"b/{path}"))
            parts.append(f"diff --git a/{path} b/{path}\n{body}")
        text = "".join(parts)
        encoded = text.encode("utf-8")
        if len(encoded) > max_bytes:
            return encoded[:max_bytes].decode("utf-8", "ignore"), True
        return text, False
