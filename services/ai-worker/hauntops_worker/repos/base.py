"""
Repository adapter interface. The investigation core reads code only through this interface, so it works the same
for every repository host and language. Adapters return what the repository holds; they never fill gaps.
"""

from __future__ import annotations

import re
from dataclasses import dataclass, field
from datetime import datetime
from typing import Protocol

# A full or abbreviated commit id, or a branch or tag name. Never starts with "-" so it cannot become a git option.
_REF = re.compile(r"^[A-Za-z0-9][A-Za-z0-9._/-]{0,199}$")


class RepositoryUnavailable(Exception):
    """The repository cannot be read. The message is shown to users as a limitation, so it names the reason plainly."""


@dataclass(frozen=True)
class FileEntry:
    path: str
    size: int


@dataclass(frozen=True)
class CommitInfo:
    sha: str
    parents: tuple[str, ...]
    author_name: str
    authored_at: datetime
    committed_at: datetime
    subject: str
    files_changed: tuple[str, ...] = field(default_factory=tuple)


@dataclass(frozen=True)
class FileTree:
    commit: str
    files: tuple[FileEntry, ...]
    truncated: bool


class RepositoryAdapter(Protocol):
    """Read-only access to one repository."""

    @property
    def display_name(self) -> str: ...

    def resolve(self, ref: str) -> str:
        """Full commit id for a branch, tag or commit. Raises RepositoryUnavailable if it does not exist."""
        ...

    def list_files(self, commit: str, max_files: int) -> FileTree: ...

    def read_file(self, commit: str, path: str, max_bytes: int) -> str | None:
        """UTF-8 text of a file at a commit, or None if missing, binary or larger than max_bytes."""
        ...

    def read_files(self, commit: str, paths: list[str], max_bytes: int) -> dict[str, str | None]:
        """Like read_file for many paths at once. Every requested path is a key."""
        ...

    def commits(self, ref: str, since: datetime | None, until: datetime | None, limit: int) -> list[CommitInfo]:
        """Commits reachable from ref, newest first, filtered by committer date."""
        ...

    def archive(self, commit: str, max_bytes: int) -> bytes:
        """gzip tar of the files at a commit. Raises RepositoryUnavailable when larger than max_bytes."""
        ...

    def diff(self, commit: str, max_bytes: int) -> tuple[str, bool]:
        """Unified diff of a commit against its first parent, and whether it was truncated."""
        ...


def check_ref(ref: str) -> str:
    if not _REF.fullmatch(ref) or ".." in ref:
        raise RepositoryUnavailable(f"'{ref[:60]}' is not a valid branch, tag or commit name.")
    return ref


def check_path(path: str) -> str:
    """Repository-relative path with forward slashes. Rejects absolute paths, '..' segments and option-like names."""
    p = path.replace("\\", "/").strip()
    if not p or p.startswith(("/", "-")) or ":" in p or any(part in ("", "..") for part in p.split("/")):
        raise RepositoryUnavailable(f"'{path[:120]}' is not a valid repository path.")
    return p
