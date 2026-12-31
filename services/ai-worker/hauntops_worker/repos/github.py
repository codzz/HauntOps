"""
Read-only GitHub adapter (REST API v3).

- Files come from one tarball per commit, downloaded once and kept in memory (at most two commits, 50 MB each).
  GitHub redirects tarball downloads to codeload.github.com; only that host is followed, over HTTPS, and the token
  is not sent there (the redirect URL carries its own short-lived grant).
- Commit history and diffs come from the commits API, so no clone and no git binary are needed.
- The token is held as SecretStr, sent only to the configured API host, and never logged or put in an error.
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

_REPO_URL = re.compile(r"^https://([A-Za-z0-9.:\[\]-]+)/([A-Za-z0-9](?:[A-Za-z0-9-]{0,38}))/([A-Za-z0-9._-]{1,100}?)(?:\.git)?/?$")
_PUBLIC_HOST = "github.com"
_PUBLIC_API = "https://api.github.com"
_DOWNLOAD_HOST = "codeload.github.com"
MAX_TARBALL_BYTES = MAX_ARCHIVE_BYTES
_TIMEOUT = httpx.Timeout(20.0, connect=10.0)


def parse_repository_url(url: str, enterprise: bool = False) -> tuple[str, str]:
    return _parse(url, enterprise)[1:]


def _parse(url: str, enterprise: bool) -> tuple[str, str, str]:
    """(host, owner, repo). Only github.com unless the repository is on GitHub Enterprise Server."""
    m = _REPO_URL.fullmatch(url.strip())
    if not m or (not enterprise and m.group(1).lower() != _PUBLIC_HOST):
        raise RepositoryUnavailable("The repository URL is not a github.com repository (https://github.com/<owner>/<repo>).")
    return m.group(1).lower(), m.group(2), m.group(3)


class GitHubRepository:
    def __init__(self, url: str, token: SecretStr | None, api_base: str = _PUBLIC_API,
                 transport: httpx.BaseTransport | None = None, allow_private: bool = False) -> None:
        host = urlsplit(url.strip()).netloc.lower()
        self._host, self._owner, self._repo = _parse(url, enterprise=host != _PUBLIC_HOST)
        enterprise = self._host != _PUBLIC_HOST
        # GitHub Enterprise Server answers its API under https://{host}/api/v3 unless its settings say otherwise.
        self._api = (f"https://{self._host}/api/v3" if enterprise and api_base.rstrip("/") == _PUBLIC_API else api_base).rstrip("/")
        # Downloads may be redirected to GitHub's download host, or on Enterprise to the server itself.
        self._download_hosts = {_DOWNLOAD_HOST} | ({urlsplit(self._api).hostname or "", self._host.split(":")[0]} if enterprise else set())
        if enterprise:
            for address in {f"https://{self._host}", self._api}:
                try:
                    check_url(address, allow_private)
                except OutboundRefused as ex:
                    raise RepositoryUnavailable(str(ex)) from None
        self._token = token
        # GitHub Enterprise is re-checked on every connection, so DNS that changes after the check above cannot redirect it.
        if transport is None and enterprise:
            transport = guarded_transport(allow_private)
        self._client = httpx.Client(timeout=_TIMEOUT, follow_redirects=False, transport=transport,
                                    headers={"User-Agent": "HauntOps/0.1 (+self-hosted)", "X-GitHub-Api-Version": "2022-11-28"})
        self._trees = TreeCache(self._download)
        self._resolved: dict[str, str] = {}

    @property
    def display_name(self) -> str:
        return f"github:{self._owner}/{self._repo}"

    # ---- HTTP ---------------------------------------------------------------------------------------------------

    def _get(self, path: str, accept: str = "application/vnd.github+json", params: dict[str, str] | None = None,
             max_bytes: int = 5_000_000) -> tuple[httpx.Response, bytes, bool]:
        url = f"{self._api}/repos/{self._owner}/{self._repo}{path}"
        headers = {"Accept": accept}
        if self._token is not None:
            headers["Authorization"] = f"Bearer {self._token.get_secret_value()}"
        try:
            with self._client.stream("GET", url, headers=headers, params=params) as response:
                body, truncated = read_capped(response, max_bytes)
        except httpx.HTTPError as ex:
            raise RepositoryUnavailable(f"GitHub could not be reached ({type(ex).__name__}).") from None
        return response, body, truncated

    def _check(self, response: httpx.Response, what: str) -> None:
        if response.status_code in (200, 302):
            return
        if response.status_code == 401:
            raise RepositoryUnavailable("GitHub rejected the token (HTTP 401). Save a new token on the Integrations page.")
        if response.status_code in (403, 429):
            reset = response.headers.get("x-ratelimit-reset")
            if response.headers.get("x-ratelimit-remaining") == "0":
                if self._token is None:
                    raise RepositoryUnavailable(f"GitHub's limit for reading without a token (60 requests an hour) is used up (resets at Unix "
                                                f"time {reset}). Add a read-only token on the Integrations page for a higher limit.")
                raise RepositoryUnavailable(f"The GitHub API rate limit is exhausted (resets at Unix time {reset}).")
            raise RepositoryUnavailable(f"GitHub refused access to {what} (HTTP {response.status_code}).")
        if response.status_code in (404, 422):
            if self._token is None:
                raise RepositoryUnavailable(f"GitHub has no {what} in {self._owner}/{self._repo} that can be read without a token. If the "
                                            "repository is private, add a read-only token on the Integrations page.")
            raise RepositoryUnavailable(f"GitHub has no {what} in {self._owner}/{self._repo}, or the token cannot see it.")
        raise RepositoryUnavailable(f"GitHub answered HTTP {response.status_code} for {what}.")

    # ---- adapter --------------------------------------------------------------------------------------------------

    def resolve(self, ref: str) -> str:
        # Without a token GitHub allows 60 API requests an hour. A full commit id names itself, and a branch is resolved
        # once per adapter (one job), so reading many files does not spend one request each.
        check_ref(ref)
        if re.fullmatch(r"[0-9a-f]{40}|[0-9a-f]{64}", ref):
            return ref
        if ref in self._resolved:
            return self._resolved[ref]
        self._resolved[ref] = self._resolve(ref)
        return self._resolved[ref]

    def _resolve(self, ref: str) -> str:
        response, body, _ = self._get(f"/commits/{quote(ref, safe='')}", accept="application/vnd.github.sha", max_bytes=200)
        self._check(response, f"commit or branch '{ref}'")
        sha = body.decode("ascii", "replace").strip()
        if not re.fullmatch(r"[0-9a-f]{40,64}", sha):
            raise RepositoryUnavailable(f"GitHub returned an unexpected commit id for '{ref}'.")
        return sha

    def _tree(self, sha: str) -> dict[str, bytes]:
        return self._trees.get(sha)

    def _download(self, sha: str) -> dict[str, bytes]:
        response, _, _ = self._get(f"/tarball/{sha}", max_bytes=0)
        self._check(response, f"commit {sha[:10]}")
        location = response.headers.get("location", "")
        target = urlsplit(location)
        if response.status_code != 302 or target.scheme != "https" or target.hostname not in self._download_hosts:
            raise RepositoryUnavailable("GitHub did not redirect the download to its own download host, so it was not followed.")
        try:
            # The redirect URL carries its own grant; the API token is deliberately not sent to the download host.
            with self._client.stream("GET", location) as download:
                if download.status_code != 200:
                    raise RepositoryUnavailable(f"Downloading commit {sha[:10]} failed (HTTP {download.status_code}).")
                data, truncated = read_capped(download, MAX_TARBALL_BYTES)
        except httpx.HTTPError as ex:
            raise RepositoryUnavailable(f"Downloading commit {sha[:10]} failed ({type(ex).__name__}).") from None
        if truncated:
            raise RepositoryUnavailable(f"The repository at {sha[:10]} is larger than {MAX_TARBALL_BYTES // (1024 * 1024)} MB compressed.")
        return unpack_tar(data)

    def list_files(self, commit: str, max_files: int) -> FileTree:
        sha = self.resolve(commit)
        return file_tree(sha, self._tree(sha), max_files)

    def read_file(self, commit: str, path: str, max_bytes: int) -> str | None:
        return self.read_files(commit, [path], max_bytes)[path]

    def read_files(self, commit: str, paths: list[str], max_bytes: int) -> dict[str, str | None]:
        return texts(self._tree(self.resolve(commit)), paths, max_bytes)

    def archive(self, commit: str, max_bytes: int) -> bytes:
        return pack_tar(self._tree(self.resolve(commit)), max_bytes)

    def commits(self, ref: str, since: datetime | None, until: datetime | None, limit: int) -> list[CommitInfo]:
        sha = self.resolve(ref)
        params = {"sha": sha, "per_page": str(max(1, min(limit, 100)))}
        if since is not None:
            params["since"] = since.isoformat()
        if until is not None:
            params["until"] = until.isoformat()
        response, body, truncated = self._get("/commits", params=params)
        self._check(response, "commit history")
        if truncated:
            raise RepositoryUnavailable("GitHub's commit list was larger than expected.")
        result: list[CommitInfo] = []
        for item in httpx.Response(200, content=body).json()[:limit]:
            detail_response, detail, _ = self._get(f"/commits/{item['sha']}")
            self._check(detail_response, f"commit {item['sha'][:10]}")
            data = httpx.Response(200, content=detail).json()
            commit = data["commit"]
            result.append(CommitInfo(
                sha=data["sha"], parents=tuple(p["sha"] for p in data.get("parents", [])),
                author_name=commit["author"]["name"], authored_at=datetime.fromisoformat(commit["author"]["date"]),
                committed_at=datetime.fromisoformat(commit["committer"]["date"]),
                subject=commit["message"].splitlines()[0] if commit["message"] else "",
                files_changed=tuple(f["filename"] for f in data.get("files", [])),
            ))
        return result

    def diff(self, commit: str, max_bytes: int) -> tuple[str, bool]:
        sha = self.resolve(commit)
        response, body, truncated = self._get(f"/commits/{sha}", accept="application/vnd.github.diff", max_bytes=max_bytes)
        self._check(response, f"the diff of {sha[:10]}")
        return body.decode("utf-8", "replace"), truncated

