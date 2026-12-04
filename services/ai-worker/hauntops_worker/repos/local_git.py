"""
Adapter for git repositories on the worker's own disk, referenced as "local:<name>" under one configured root.

Only names matching a strict pattern are accepted and the resolved path must stay under the root, so a project
cannot point the worker at arbitrary directories. Every git call has a timeout and output caps, and runs without
hooks, pagers, credential helpers or network access.
"""

from __future__ import annotations

import os
import re
import subprocess
from datetime import datetime
from pathlib import Path

from hauntops_worker.repos.base import CommitInfo, FileEntry, FileTree, RepositoryUnavailable, check_path, check_ref

_NAME = re.compile(r"^[a-z0-9][a-z0-9._-]{0,99}$")
_TIMEOUT_SECONDS = 20
_MAX_OUTPUT_BYTES = 20_000_000
_SEP = "\x1f"
_REC = "\x1e"


class LocalGitRepository:
    def __init__(self, root: Path, name: str) -> None:
        if not _NAME.fullmatch(name) or ".." in name:
            raise RepositoryUnavailable(f"'{name[:60]}' is not a valid local repository name.")
        base = root.resolve()
        path = (base / name).resolve()
        if path.parent != base:
            raise RepositoryUnavailable("Local repository path escapes the configured repository root.")
        if not (path / ".git").exists():
            raise RepositoryUnavailable(f"Local repository '{name}' was not found under the worker's repository root.")
        self._path = path
        self._name = name

    @property
    def display_name(self) -> str:
        return f"local:{self._name}"

    def _git(self, *args: str, max_bytes: int = _MAX_OUTPUT_BYTES, check: bool = True) -> tuple[bytes, bool]:
        env = {
            "PATH": os.environ.get("PATH", ""), "HOME": str(self._path), "GIT_TERMINAL_PROMPT": "0",
            "GIT_CONFIG_NOSYSTEM": "1", "GIT_CONFIG_GLOBAL": os.devnull, "LC_ALL": "C",
        }
        if os.name == "nt":
            env["SYSTEMROOT"] = os.environ.get("SYSTEMROOT", "")
        cmd = ["git", "--no-pager", "-c", f"safe.directory={self._path.as_posix()}", "-c", "core.hooksPath=/dev/null",
               "-c", "core.quotePath=false", "-C", str(self._path), *args]
        try:
            proc = subprocess.run(cmd, capture_output=True, timeout=_TIMEOUT_SECONDS, env=env, stdin=subprocess.DEVNULL)
        except subprocess.TimeoutExpired as ex:
            raise RepositoryUnavailable(f"git {args[0]} timed out after {_TIMEOUT_SECONDS} seconds.") from ex
        except FileNotFoundError as ex:
            raise RepositoryUnavailable("git is not installed in the worker.") from ex
        if check and proc.returncode != 0:
            message = proc.stderr.decode("utf-8", "replace").strip().splitlines()
            raise RepositoryUnavailable(f"git {args[0]} failed: {message[-1][:300] if message else 'unknown error'}")
        out = proc.stdout
        truncated = len(out) > max_bytes
        return (out[:max_bytes] if truncated else out), truncated

    def resolve(self, ref: str) -> str:
        check_ref(ref)
        out, _ = self._git("rev-parse", "--verify", "--quiet", "--end-of-options", f"{ref}^{{commit}}", check=False)
        sha = out.decode().strip()
        if not re.fullmatch(r"[0-9a-f]{40,64}", sha):
            raise RepositoryUnavailable(f"'{ref}' does not exist in {self.display_name}.")
        return sha

    def list_files(self, commit: str, max_files: int) -> FileTree:
        sha = self.resolve(commit)
        out, cut = self._git("ls-tree", "-r", "-l", "-z", "--full-tree", sha)
        files: list[FileEntry] = []
        truncated = cut
        for record in out.split(b"\0"):
            if not record:
                continue
            meta, _, path = record.partition(b"\t")
            parts = meta.split()
            if len(parts) < 4 or parts[1] != b"blob":
                continue  # submodules and other non-file entries
            if len(files) >= max_files:
                truncated = True
                break
            size = int(parts[3]) if parts[3].isdigit() else 0
            files.append(FileEntry(path.decode("utf-8", "replace"), size))
        return FileTree(sha, tuple(files), truncated)

    def read_file(self, commit: str, path: str, max_bytes: int) -> str | None:
        sha = self.resolve(commit)
        rel = check_path(path)
        size_out, _ = self._git("cat-file", "-s", f"{sha}:{rel}", check=False)
        size = size_out.decode().strip()
        if not size.isdigit() or int(size) > max_bytes:
            return None
        out, _ = self._git("cat-file", "blob", f"{sha}:{rel}", max_bytes=max_bytes)
        if b"\0" in out[:8000]:
            return None  # binary
        try:
            return out.decode("utf-8")
        except UnicodeDecodeError:
            return None

    def read_files(self, commit: str, paths: list[str], max_bytes: int) -> dict[str, str | None]:
        sha = self.resolve(commit)
        rels = [check_path(p) for p in paths]
        result: dict[str, str | None] = dict.fromkeys(paths)
        if not rels:
            return result
        request = "".join(f"{sha}:{r}\n" for r in rels).encode("utf-8")
        cmd = ["git", "--no-pager", "-c", f"safe.directory={self._path.as_posix()}", "-C", str(self._path), "cat-file", "--batch"]
        env = {"PATH": os.environ.get("PATH", ""), "HOME": str(self._path), "GIT_CONFIG_NOSYSTEM": "1",
               "GIT_CONFIG_GLOBAL": os.devnull, "GIT_TERMINAL_PROMPT": "0", "LC_ALL": "C"}
        if os.name == "nt":
            env["SYSTEMROOT"] = os.environ.get("SYSTEMROOT", "")
        try:
            proc = subprocess.run(cmd, input=request, capture_output=True, timeout=_TIMEOUT_SECONDS * 3, env=env)
        except subprocess.TimeoutExpired as ex:
            raise RepositoryUnavailable("git cat-file timed out while reading files.") from ex
        if proc.returncode != 0:
            raise RepositoryUnavailable("git cat-file failed while reading files.")
        out, pos = proc.stdout, 0
        for original in paths:
            end = out.find(b"\n", pos)
            if end < 0:
                break
            header = out[pos:end].split()
            pos = end + 1
            if len(header) != 3 or header[1] != b"blob":
                continue  # "<name> missing", or a tree
            size = int(header[2])
            body = out[pos:pos + size]
            pos += size + 1  # content is followed by a newline
            if size > max_bytes or b"\0" in body[:8000]:
                continue
            try:
                result[original] = body.decode("utf-8")
            except UnicodeDecodeError:
                continue
        return result

    def commits(self, ref: str, since: datetime | None, until: datetime | None, limit: int) -> list[CommitInfo]:
        sha = self.resolve(ref)
        args = ["log", f"--max-count={max(1, min(limit, 500))}", "--name-only", "--no-renames",
                f"--format={_REC}%H{_SEP}%P{_SEP}%an{_SEP}%aI{_SEP}%cI{_SEP}%s"]
        if since is not None:
            args.append(f"--since={since.isoformat()}")
        if until is not None:
            args.append(f"--until={until.isoformat()}")
        out, _ = self._git(*args, sha, "--")
        result: list[CommitInfo] = []
        for chunk in out.decode("utf-8", "replace").split(_REC):
            if not chunk.strip():
                continue
            header, _, names = chunk.partition("\n")
            fields = header.split(_SEP)
            if len(fields) != 6:
                continue
            result.append(CommitInfo(
                sha=fields[0], parents=tuple(p for p in fields[1].split() if p), author_name=fields[2],
                authored_at=datetime.fromisoformat(fields[3]), committed_at=datetime.fromisoformat(fields[4]),
                subject=fields[5], files_changed=tuple(n for n in names.splitlines() if n.strip()),
            ))
        return result

    def archive(self, commit: str, max_bytes: int) -> bytes:
        sha = self.resolve(commit)
        out, truncated = self._git("archive", "--format=tar.gz", sha, max_bytes=max_bytes)
        if truncated:
            raise RepositoryUnavailable(f"The repository at {sha[:10]} is larger than {max_bytes // (1024 * 1024)} MB compressed.")
        return out

    def diff(self, commit: str, max_bytes: int) -> tuple[str, bool]:
        sha = self.resolve(commit)
        # --root shows the first commit as an addition of every file.
        out, truncated = self._git("show", "--root", "--format=", "--no-color", "--no-ext-diff", "--patch", sha, "--",
                                   max_bytes=max_bytes)
        return out.decode("utf-8", "replace"), truncated
