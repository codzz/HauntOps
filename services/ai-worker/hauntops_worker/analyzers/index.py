"""
Symbol index over one commit, and stack-frame matching. Language-agnostic: every language-specific step goes
through an Analyzer from the registry. A frame that matches nothing is reported as unmatched, never guessed.
"""

from __future__ import annotations

from collections import Counter, defaultdict
from dataclasses import dataclass, field
from pathlib import PurePosixPath

from hauntops_worker.analyzers.base import Analyzer
from hauntops_worker.contracts.generated.code_analysis_schema import FrameMatch, MatchedBy, StackFrame, Symbol
from hauntops_worker.languages.base import is_ignored
from hauntops_worker.languages.extensions import EXTENSIONS
from hauntops_worker.repos import FileEntry, RepositoryAdapter

MAX_INDEXED_FILES = 3000
MAX_FILE_BYTES = 256_000
MAX_TOTAL_BYTES = 40_000_000
_BATCH = 200
# Languages whose frame paths are rebuilt from the package (Java prints only the file name): the whole package path
# must match, or a library's Orders.java would be pinned to an unrelated repository file with the same name.
_PACKAGE_PATH_LANGUAGES = frozenset({"Java"})


@dataclass
class SymbolIndex:
    commit: str
    symbols: list[Symbol] = field(default_factory=list)
    files_indexed: int = 0
    limitations: list[str] = field(default_factory=list)
    _by_path: dict[str, list[Symbol]] = field(default_factory=lambda: defaultdict(list))
    _paths: set[str] = field(default_factory=set)

    def add(self, path: str, symbols: list[Symbol]) -> None:
        self._paths.add(path)
        self.files_indexed += 1
        self.symbols.extend(symbols)
        self._by_path[path].extend(symbols)

    # ---- matching ---------------------------------------------------------------------------------------------

    def resolve_path(self, frame_path: str) -> list[str]:
        """
        Repository files a frame path can refer to. Deployed paths carry a prefix the repository does not have
        (for example /app/), so files are ranked by how many trailing path segments they share with the frame.
        The file name must always match. Several files with the same best score make the match ambiguous.
        """
        frame_parts = [p for p in frame_path.replace("\\", "/").split("/") if p and p != "."]
        if not frame_parts:
            return []
        best, hits = 0, []
        for path in self._paths:
            parts = path.split("/")
            shared = 0
            while shared < min(len(parts), len(frame_parts)) and parts[-1 - shared] == frame_parts[-1 - shared]:
                shared += 1
            if shared == 0:
                continue
            if shared > best:
                best, hits = shared, [path]
            elif shared == best:
                hits.append(path)
        return sorted(hits)

    def match(self, frame: StackFrame) -> FrameMatch:
        same_language = [s for s in self.symbols if s.language == frame.language]
        if frame.path:
            paths = self.resolve_path(frame.path)
            if frame.language in _PACKAGE_PATH_LANGUAGES:
                paths = [p for p in paths if p == frame.path or p.endswith("/" + frame.path)]
            if len(paths) == 1 and frame.line:
                enclosing = [s for s in self._by_path[paths[0]] if s.startLine <= frame.line <= s.endLine]
                if enclosing:
                    inner = min(enclosing, key=lambda s: (s.endLine - s.startLine, -s.startLine))
                    return FrameMatch(frame=frame, symbol=inner, matchedBy=MatchedBy.file_and_line, candidates=1,
                                      note=f"Line {frame.line} of {paths[0]} is inside {inner.qualifiedName}.")
                return FrameMatch(frame=frame, symbol=None, matchedBy=MatchedBy.none, candidates=0,
                                  note=f"{paths[0]} exists, but no declaration in it contains line {frame.line}.")
            if len(paths) > 1:
                return FrameMatch(frame=frame, symbol=None, matchedBy=MatchedBy.none, candidates=len(paths),
                                  note=f"The frame path matches {len(paths)} repository files; it is ambiguous.")
        if frame.symbol:
            wanted = frame.symbol.strip(".")
            exact = [s for s in same_language if s.qualifiedName == wanted or s.qualifiedName.endswith("." + wanted)]
            if exact:
                first = sorted(exact, key=lambda s: (s.path, s.startLine))[0]
                note = (f"{wanted} is declared at {first.path}:{first.startLine}." if len(exact) == 1 else
                        f"{len(exact)} declarations match {wanted} (for example overloads); the first is shown.")
                return FrameMatch(frame=frame, symbol=first, matchedBy=MatchedBy.qualified_name, candidates=len(exact), note=note)
            last = wanted.rsplit(".", 1)[-1]
            by_name = [s for s in same_language if s.name == last]
            if by_name:
                first = sorted(by_name, key=lambda s: (s.path, s.startLine))[0]
                return FrameMatch(frame=frame, symbol=first, matchedBy=MatchedBy.name_only, candidates=len(by_name),
                                  note=f"Only the name {last} matches ({len(by_name)} declaration(s)); the containing type or module differs. Weak match.")
        reason = "its file is not in the repository" if frame.path else "no declaration has that name"
        return FrameMatch(frame=frame, symbol=None, matchedBy=MatchedBy.none, candidates=0,
                          note=f"No repository symbol matches this frame: {reason}. It may belong to a library or the runtime.")


def build_index(repo: RepositoryAdapter, commit: str, files: tuple[FileEntry, ...], analyzers: list[Analyzer]) -> SymbolIndex:
    index = SymbolIndex(commit=commit)
    by_ext = {ext: a for a in analyzers for ext in a.extensions}
    wanted: list[tuple[FileEntry, Analyzer]] = []
    unsupported: Counter[str] = Counter()
    skipped_large = 0
    for f in files:
        if is_ignored(f.path):
            continue
        suffix = PurePosixPath(f.path).suffix.lower()
        analyzer = by_ext.get(suffix)
        if analyzer is None:
            if suffix in EXTENSIONS and not f.path.endswith(".d.ts"):
                unsupported[EXTENSIONS[suffix]] += 1
            continue
        if f.size > MAX_FILE_BYTES:
            skipped_large += 1
            continue
        wanted.append((f, analyzer))

    total = 0
    if len(wanted) > MAX_INDEXED_FILES:
        index.limitations.append(f"{len(wanted)} source files could be analyzed; only the first {MAX_INDEXED_FILES} were indexed.")
        wanted = wanted[:MAX_INDEXED_FILES]
    for i in range(0, len(wanted), _BATCH):
        batch = wanted[i:i + _BATCH]
        if total >= MAX_TOTAL_BYTES:
            index.limitations.append(f"Indexing stopped after {MAX_TOTAL_BYTES // 1_000_000} MB of source.")
            break
        texts = repo.read_files(commit, [f.path for f, _ in batch], MAX_FILE_BYTES)
        for f, analyzer in batch:
            text = texts.get(f.path)
            if text is None:
                index.limitations.append(f"{f.path} could not be read as UTF-8 text and was not indexed.")
                continue
            total += len(text)
            try:
                index.add(f.path, analyzer.symbols(f.path, text))
            except (SyntaxError, ValueError, RecursionError, MemoryError) as ex:
                index.limitations.append(f"{f.path} could not be parsed by {analyzer.name} ({type(ex).__name__}); its symbols are missing.")
    if skipped_large:
        index.limitations.append(f"{skipped_large} source file(s) over {MAX_FILE_BYTES // 1000} KB were not indexed.")
    for language, count in sorted(unsupported.items()):
        index.limitations.append(f"{count} {language} file(s) were not indexed: no code analyzer for {language} yet.")
    return index
