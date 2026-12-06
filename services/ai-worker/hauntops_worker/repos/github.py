"""
Read-only GitHub adapter (REST API v3).

- Files come from one tarball per commit, downloaded once and kept in memory (at most two commits, 50 MB each).
  GitHub redirects tarball downloads to codeload.github.com; only that host is followed, over HTTPS, and the token
  is not sent there (the redirect URL carries its own short-lived grant).
- Commit history and diffs come from the commits API, so no clone and no git binary are needed.
- The token is held as SecretStr, sent only to the configured API host, and never logged or put in an error.
"""

from __future__ import annotations

import io
import re
import tarfile
from collections import OrderedDict
from datetime import datetime
from urllib.parse import quote, urlsplit

import httpx
from pydantic import SecretStr

from hauntops_worker.repos.base import CommitInfo, FileEntry, FileTree, RepositoryUnavailable, check_path, check_ref

_REPO_URL = re.compile(r"^https://github\.com/([A-Za-z0-9](?:[A-Za-z0-9-]{0,38}))/([A-Za-z0-9._-]{1,100}?)(?:\.git)?/?$")
_DOWNLOAD_HOST = "codeload.github.com"
MAX_TARBALL_BYTES = 50 * 1024 * 1024
_TIMEOUT = httpx.Timeout(20.0, connect=10.0)


def parse_repository_url(url: str) -> tuple[str, str]:
    m = _REPO_URL.fullmatch(url.strip())
    if not m:
        raise RepositoryUnavailable("The repository URL is not a github.com repository (https://github.com/<owner>/<repo>).")
    return m.group(1), m.group(2)


class GitHubRepository:
    def __init__(self, url: str, token: SecretStr | None, api_base: str = "https://api.github.com",
                 transport: httpx.BaseTransport | None = None) -> None:
        self._owner, self._repo = parse_repository_url(url)
        self._api = api_base.rstrip("/")
        self._token = token
        self._client = httpx.Client(timeout=_TIMEOUT, follow_redirects=False, transport=transport,
                                    headers={"User-Agent": "HauntOps/0.1 (+self-hosted)", "X-GitHub-Api-Version": "2022-11-28"})
        self._trees: OrderedDict[str, dict[str, bytes]] = OrderedDict()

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
                body, truncated = _read_capped(response, max_bytes)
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
        check_ref(ref)
        response, body, _ = self._get(f"/commits/{quote(ref, safe='')}", accept="application/vnd.github.sha", max_bytes=200)
        self._check(response, f"commit or branch '{ref}'")
        sha = body.decode("ascii", "replace").strip()
        if not re.fullmatch(r"[0-9a-f]{40,64}", sha):
            raise RepositoryUnavailable(f"GitHub returned an unexpected commit id for '{ref}'.")
        return sha

    def _tree(self, sha: str) -> dict[str, bytes]:
        if sha in self._trees:
            self._trees.move_to_end(sha)
            return self._trees[sha]
        response, _, _ = self._get(f"/tarball/{sha}", max_bytes=0)
        self._check(response, f"commit {sha[:10]}")
        location = response.headers.get("location", "")
        target = urlsplit(location)
        if response.status_code != 302 or target.scheme != "https" or target.hostname != _DOWNLOAD_HOST:
            raise RepositoryUnavailable("GitHub did not redirect the download to codeload.github.com, so it was not followed.")
        try:
            # The redirect URL carries its own grant; the API token is deliberately not sent to the download host.
            with self._client.stream("GET", location) as download:
                if download.status_code != 200:
                    raise RepositoryUnavailable(f"Downloading commit {sha[:10]} failed (HTTP {download.status_code}).")
                data, truncated = _read_capped(download, MAX_TARBALL_BYTES)
        except httpx.HTTPError as ex:
            raise RepositoryUnavailable(f"Downloading commit {sha[:10]} failed ({type(ex).__name__}).") from None
        if truncated:
            raise RepositoryUnavailable(f"The repository at {sha[:10]} is larger than {MAX_TARBALL_BYTES // (1024 * 1024)} MB compressed.")
        files = _unpack(data)
        self._trees[sha] = files
        while len(self._trees) > 2:
            self._trees.popitem(last=False)
        return files

    def list_files(self, commit: str, max_files: int) -> FileTree:
        sha = self.resolve(commit)
        files = self._tree(sha)
        entries = tuple(FileEntry(p, len(b)) for p, b in sorted(files.items())[:max_files])
        return FileTree(sha, entries, len(files) > max_files)

    def read_file(self, commit: str, path: str, max_bytes: int) -> str | None:
        return self.read_files(commit, [path], max_bytes)[path]

    def read_files(self, commit: str, paths: list[str], max_bytes: int) -> dict[str, str | None]:
        files = self._tree(self.resolve(commit))
        result: dict[str, str | None] = {}
        for original in paths:
            data = files.get(check_path(original))
            if data is None or len(data) > max_bytes or b"\0" in data[:8000]:
                result[original] = None
                continue
            try:
                result[original] = data.decode("utf-8")
            except UnicodeDecodeError:
                result[original] = None
        return result

    def archive(self, commit: str, max_bytes: int) -> bytes:
        files = self._tree(self.resolve(commit))
        buffer = io.BytesIO()
        with tarfile.open(fileobj=buffer, mode="w:gz") as tar:
            for path, data in sorted(files.items()):
                info = tarfile.TarInfo(path)
                info.size = len(data)
                info.mode = 0o644
                tar.addfile(info, io.BytesIO(data))
        out = buffer.getvalue()
        if len(out) > max_bytes:
            raise RepositoryUnavailable(f"The repository is larger than {max_bytes // (1024 * 1024)} MB compressed.")
        return out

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


def _read_capped(response: httpx.Response, max_bytes: int) -> tuple[bytes, bool]:
    chunks: list[bytes] = []
    size = 0
    for chunk in response.iter_bytes():
        size += len(chunk)
        if size > max_bytes:
            remaining = max_bytes - (size - len(chunk))
            if remaining > 0:
                chunks.append(chunk[:remaining])
            return b"".join(chunks), True
        chunks.append(chunk)
    return b"".join(chunks), False


def _unpack(data: bytes) -> dict[str, bytes]:
    """Regular files of a GitHub tarball, without the "<owner>-<repo>-<sha>/" top folder. Links are skipped."""
    files: dict[str, bytes] = {}
    total = 0
    try:
        with tarfile.open(fileobj=io.BytesIO(data), mode="r:gz") as tar:
            for member in tar:
                if not member.isfile():
                    continue
                parts = member.name.split("/", 1)
                if len(parts) != 2 or not parts[1]:
                    continue
                try:
                    path = check_path(parts[1])
                except RepositoryUnavailable:
                    continue
                total += member.size
                if len(files) >= 50_000 or total > 400 * 1024 * 1024:
                    raise RepositoryUnavailable("The repository has too many files or is too large once unpacked.")
                source = tar.extractfile(member)
                if source is not None:
                    files[path] = source.read()
    except (tarfile.TarError, EOFError) as ex:
        raise RepositoryUnavailable(f"The downloaded repository archive could not be read ({type(ex).__name__}).") from None
    return files
