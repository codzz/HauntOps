"""
Read-only GitLab adapter (REST API v4), for gitlab.com and self-hosted GitLab.

- Files come from one archive per commit (`repository/archive.tar.gz`), downloaded once and kept in memory (at most two
  commits, 50 MB each). Redirects are not followed.
- History comes from `repository/commits`; the files a commit changed and its diff from `repository/commits/{sha}/diff`.
- The token is held as SecretStr, sent only to the project's own GitLab server as PRIVATE-TOKEN, and never logged or put in
  an error. A self-hosted server must use HTTPS and, unless the installation allows it, a public address.
"""

from __future__ import annotations

import re
from datetime import datetime
from urllib.parse import quote, urlsplit

import httpx
from pydantic import SecretStr

from hauntops_worker.net.guard import OutboundRefused, check_url, guarded_transport
from hauntops_worker.repos.archive import (
    MAX_ARCHIVE_BYTES,
    TreeCache,
    file_tree,
    pack_tar,
    read_capped,
    texts,
    unpack_tar,
)
from hauntops_worker.repos.base import CommitInfo, FileTree, RepositoryUnavailable, check_ref

_SEGMENT = re.compile(r"^[A-Za-z0-9_.][A-Za-z0-9_.-]{0,254}$")
_TIMEOUT = httpx.Timeout(20.0, connect=10.0)
_PUBLIC_HOST = "gitlab.com"


def parse_gitlab_url(url: str) -> tuple[str, str]:
    """(server base URL, project path) of a stored GitLab project URL."""
    parts = urlsplit(url.strip())
    segments = [s for s in parts.path.split("/") if s]
    if parts.scheme != "https" or not parts.hostname or len(segments) < 2 or not all(_SEGMENT.fullmatch(s) for s in segments):
        raise RepositoryUnavailable("The repository URL is not a GitLab project (https://gitlab.com/<group>/<project>).")
    return f"https://{parts.netloc.lower()}", "/".join(segments)


class GitLabRepository:
    def __init__(self, url: str, token: SecretStr | None, transport: httpx.BaseTransport | None = None,
                 allow_private: bool = False) -> None:
        self._base, self._path = parse_gitlab_url(url)
        if urlsplit(self._base).hostname != _PUBLIC_HOST:
            try:
                check_url(self._base, allow_private)
            except OutboundRefused as ex:
                raise RepositoryUnavailable(str(ex)) from None
        self._token = token
        self._project = f"{self._base}/api/v4/projects/{quote(self._path, safe='')}"
        # A self-hosted server is re-checked on every connection, so DNS that changes after the check above cannot redirect it.
        if transport is None and urlsplit(self._base).hostname != _PUBLIC_HOST:
            transport = guarded_transport(allow_private)
        self._client = httpx.Client(timeout=_TIMEOUT, follow_redirects=False, transport=transport,
                                    headers={"User-Agent": "HauntOps/0.1 (+self-hosted)"})
        self._trees = TreeCache(self._download)
        self._resolved: dict[str, str] = {}

    @property
    def display_name(self) -> str:
        return f"gitlab:{self._path}"

    # ---- HTTP ---------------------------------------------------------------------------------------------------

    def _get(self, path: str, params: dict[str, str] | None = None, max_bytes: int = 5_000_000) -> tuple[httpx.Response, bytes, bool]:
        headers = {"Accept": "application/json"}
        if self._token is not None:
            headers["PRIVATE-TOKEN"] = self._token.get_secret_value()
        try:
            with self._client.stream("GET", f"{self._project}{path}", headers=headers, params=params) as response:
                body, truncated = read_capped(response, max_bytes)
        except httpx.HTTPError as ex:
            raise RepositoryUnavailable(f"GitLab could not be reached ({type(ex).__name__}).") from None
        return response, body, truncated

    def _check(self, response: httpx.Response, what: str) -> None:
        status = response.status_code
        if status == 200:
            return
        if status == 401:
            raise RepositoryUnavailable("GitLab refused the token (HTTP 401). Save a new token on the Integrations page.")
        if status == 429:
            raise RepositoryUnavailable("GitLab's rate limit is used up for now; the next investigation can try again.")
        if status in (403, 404):
            if self._token is None:
                raise RepositoryUnavailable(f"GitLab has no {what} in {self._path} that can be read without a token. If the project "
                                            "is private, add a read-only token (read_repository) on the Integrations page.")
            raise RepositoryUnavailable(f"GitLab: {what} in {self._path} was not found or not readable with this token (HTTP {status}).")
        raise RepositoryUnavailable(f"GitLab answered HTTP {status} for {what}.")

    def _json(self, path: str, what: str, params: dict[str, str] | None = None) -> object:
        response, body, truncated = self._get(path, params=params)
        self._check(response, what)
        if truncated:
            raise RepositoryUnavailable(f"GitLab's answer for {what} was larger than expected.")
        try:
            return httpx.Response(200, content=body).json()
        except ValueError:
            raise RepositoryUnavailable(f"GitLab's answer for {what} was not JSON.") from None

    # ---- adapter --------------------------------------------------------------------------------------------------

    def resolve(self, ref: str) -> str:
        check_ref(ref)
        if ref in self._resolved:
            return self._resolved[ref]
        data = self._json(f"/repository/commits/{quote(ref, safe='')}", f"commit or branch '{ref}'")
        sha = str(data.get("id", "")) if isinstance(data, dict) else ""
        if not re.fullmatch(r"[0-9a-f]{40,64}", sha):
            raise RepositoryUnavailable(f"GitLab returned an unexpected commit id for '{ref}'.")
        self._resolved[ref] = sha
        return sha

    def _download(self, sha: str) -> dict[str, bytes]:
        response, data, truncated = self._get("/repository/archive.tar.gz", params={"sha": sha}, max_bytes=MAX_ARCHIVE_BYTES)
        self._check(response, f"commit {sha[:10]}")
        if truncated:
            raise RepositoryUnavailable(f"The repository at {sha[:10]} is larger than {MAX_ARCHIVE_BYTES // (1024 * 1024)} MB compressed.")
        return unpack_tar(data)

    def list_files(self, commit: str, max_files: int) -> FileTree:
        sha = self.resolve(commit)
        return file_tree(sha, self._trees.get(sha), max_files)

    def read_file(self, commit: str, path: str, max_bytes: int) -> str | None:
        return self.read_files(commit, [path], max_bytes)[path]

    def read_files(self, commit: str, paths: list[str], max_bytes: int) -> dict[str, str | None]:
        return texts(self._trees.get(self.resolve(commit)), paths, max_bytes)

    def archive(self, commit: str, max_bytes: int) -> bytes:
        return pack_tar(self._trees.get(self.resolve(commit)), max_bytes)

    def _changes(self, sha: str) -> list[dict[str, object]]:
        data = self._json(f"/repository/commits/{sha}/diff", f"the changes of {sha[:10]}", params={"per_page": "100"})
        return [d for d in data if isinstance(d, dict)] if isinstance(data, list) else []

    def commits(self, ref: str, since: datetime | None, until: datetime | None, limit: int) -> list[CommitInfo]:
        sha = self.resolve(ref)
        params = {"ref_name": sha, "per_page": str(max(1, min(limit, 100)))}
        if since is not None:
            params["since"] = since.isoformat()
        if until is not None:
            params["until"] = until.isoformat()
        data = self._json("/repository/commits", "commit history", params=params)
        result: list[CommitInfo] = []
        for item in (data if isinstance(data, list) else [])[:limit]:
            changes = self._changes(str(item["id"]))
            result.append(CommitInfo(
                sha=str(item["id"]), parents=tuple(str(p) for p in item.get("parent_ids", [])),
                author_name=str(item.get("author_name", "")), authored_at=datetime.fromisoformat(str(item["authored_date"])),
                committed_at=datetime.fromisoformat(str(item["committed_date"])), subject=str(item.get("title", "")),
                files_changed=tuple(sorted({str(c.get("new_path") or c.get("old_path")) for c in changes})),
            ))
        return result

    def diff(self, commit: str, max_bytes: int) -> tuple[str, bool]:
        sha = self.resolve(commit)
        parts: list[str] = []
        for change in self._changes(sha):
            old, new = str(change.get("old_path", "")), str(change.get("new_path", ""))
            source = "/dev/null" if change.get("new_file") else f"a/{old}"
            target = "/dev/null" if change.get("deleted_file") else f"b/{new}"
            body = str(change.get("diff", ""))
            parts.append(f"diff --git a/{old} b/{new}\n--- {source}\n+++ {target}\n{body}" + ("" if body.endswith("\n") else "\n"))
        text = "".join(parts)
        encoded = text.encode("utf-8")
        if len(encoded) > max_bytes:
            return encoded[:max_bytes].decode("utf-8", "ignore"), True
        return text, False
