"""
In-memory file trees shared by the hosted adapters (GitHub, GitLab, Azure DevOps): bounded downloads, unpacking a tar or
zip archive into {path: bytes} without links or unsafe paths, a two-commit cache, and the text/archive views on top.
"""

from __future__ import annotations

import io
import tarfile
import zipfile
from collections import OrderedDict
from collections.abc import Callable

import httpx

from hauntops_worker.repos.base import FileEntry, FileTree, RepositoryUnavailable, check_path

MAX_ARCHIVE_BYTES = 50 * 1024 * 1024
_MAX_FILES = 50_000
_MAX_UNPACKED = 400 * 1024 * 1024


def read_capped(response: httpx.Response, max_bytes: int) -> tuple[bytes, bool]:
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


class _Limits:
    def __init__(self) -> None:
        self.count = 0
        self.total = 0

    def add(self, size: int) -> None:
        self.count += 1
        self.total += size
        if self.count > _MAX_FILES or self.total > _MAX_UNPACKED:
            raise RepositoryUnavailable("The repository has too many files or is too large once unpacked.")


def _safe(name: str, strip_top: bool) -> str | None:
    if strip_top:
        parts = name.split("/", 1)
        if len(parts) != 2 or not parts[1]:
            return None
        name = parts[1]
    try:
        return check_path(name)
    except RepositoryUnavailable:
        return None


def unpack_tar(data: bytes, strip_top: bool = True) -> dict[str, bytes]:
    """Regular files of a gzip tar, optionally without its single top folder. Links and unsafe paths are skipped."""
    files: dict[str, bytes] = {}
    limits = _Limits()
    try:
        with tarfile.open(fileobj=io.BytesIO(data), mode="r:gz") as tar:
            for member in tar:
                if not member.isfile() or (path := _safe(member.name, strip_top)) is None:
                    continue
                limits.add(member.size)
                source = tar.extractfile(member)
                if source is not None:
                    files[path] = source.read()
    except (tarfile.TarError, EOFError) as ex:
        raise RepositoryUnavailable(f"The downloaded repository archive could not be read ({type(ex).__name__}).") from None
    return files


def unpack_zip(data: bytes, strip_top: bool = False) -> dict[str, bytes]:
    """Regular files of a zip archive. Directories, links (by their Unix mode) and unsafe paths are skipped."""
    files: dict[str, bytes] = {}
    limits = _Limits()
    try:
        with zipfile.ZipFile(io.BytesIO(data)) as archive:
            for info in archive.infolist():
                is_link = (info.external_attr >> 16) & 0o170000 == 0o120000
                if info.is_dir() or is_link or (path := _safe(info.filename, strip_top)) is None:
                    continue
                limits.add(info.file_size)
                files[path] = archive.read(info)
    except (zipfile.BadZipFile, EOFError) as ex:
        raise RepositoryUnavailable(f"The downloaded repository archive could not be read ({type(ex).__name__}).") from None
    return files


def pack_tar(files: dict[str, bytes], max_bytes: int) -> bytes:
    """A gzip tar of the files, as the test sandbox expects it."""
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


class TreeCache:
    """The unpacked files of at most two commits; `load` is called once per commit."""

    def __init__(self, load: Callable[[str], dict[str, bytes]], size: int = 2) -> None:
        self._load = load
        self._size = size
        self._trees: OrderedDict[str, dict[str, bytes]] = OrderedDict()

    def get(self, sha: str) -> dict[str, bytes]:
        if sha in self._trees:
            self._trees.move_to_end(sha)
            return self._trees[sha]
        files = self._load(sha)
        self._trees[sha] = files
        while len(self._trees) > self._size:
            self._trees.popitem(last=False)
        return files


def file_tree(sha: str, files: dict[str, bytes], max_files: int) -> FileTree:
    entries = tuple(FileEntry(p, len(b)) for p, b in sorted(files.items())[:max_files])
    return FileTree(sha, entries, len(files) > max_files)


def texts(files: dict[str, bytes], paths: list[str], max_bytes: int) -> dict[str, str | None]:
    """UTF-8 text of each path, or None if missing, binary or larger than max_bytes."""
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
