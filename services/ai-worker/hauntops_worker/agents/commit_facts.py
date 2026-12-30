"""
Two facts about each commit that its diff alone does not show: whether it can change behaviour at all, and whether it
changes something the failing code calls. Both are answered only when certain: a commit is never cleared, and a call
is never reported, on a guess.
"""

from __future__ import annotations

import re
from collections.abc import Iterable, Iterator
from dataclasses import dataclass
from tokenize import TokenError

from hauntops_worker.analyzers import SymbolIndex, references_csharp, references_python, references_script
from hauntops_worker.analyzers.code_lines import code_lines
from hauntops_worker.analyzers.diffs import Edit, before_text, sections
from hauntops_worker.analyzers.equivalence import same_code
from hauntops_worker.analyzers.references import Key, Scope, Target, TargetLines
from hauntops_worker.analyzers.syntax import CSHARP, PYTHON, family
from hauntops_worker.contracts.generated.code_analysis_schema import Kind, Symbol
from hauntops_worker.repos import CommitInfo, RepositoryAdapter, RepositoryUnavailable

MAX_FILE_BYTES = 256_000
MAX_COMPARED_FILES = 20
# A hosted repository answers for the first file read from a commit with a download of all of it (up to 50 MB).
MAX_COMPARED_COMMITS = 3
MAX_CALLED_FILES = 100
MAX_CALLED_CHARS = 4_000_000
MAX_CALLED_NAMES = 20
MAX_READERS = 20

_UNREADABLE = (SyntaxError, ValueError, RecursionError, MemoryError, TokenError)
_RUNS = frozenset({Kind.function, Kind.method, Kind.constructor, Kind.property})
_HEADER_LINE = re.compile(r"^(?:index [0-9a-f]+\.\.[0-9a-f]+(?: \d+)?|--- a/.+|\+\+\+ b/.+|)$")
_IGNORED_TEXT = re.compile(r"[\s,;()'\"\\]+")
_WORD = re.compile(r"[^\W\d]\w*")
_TOKEN = re.compile(r"\w+|[^\w\s]")
_LAYOUT, _RENAME = 0, 1  # what a commit may be limited to, in the order in which commits are compared


@dataclass(frozen=True)
class CommitChange:
    """A commit with its diff, the edits it makes to each file, and the files it creates."""

    info: CommitInfo
    diff: str
    truncated: bool
    edits: dict[str, list[Edit]]
    created: frozenset[str]


@dataclass(frozen=True)
class CalledChange:
    """A changed declaration the failing code names, or a value read by a function it names in the same file."""

    path: str
    name: str
    through: str | None = None  # that function


# ---- no effect on the code ------------------------------------------------------------------------------------------


def commits_without_code_effect(repo: RepositoryAdapter, changes: list[CommitChange]) -> tuple[frozenset[str], list[str]]:
    """Commits that change only comments, layout and the names of C# local variables, and what kept others from being compared."""
    kinds = [(kind, c) for c in changes if (kind := _may_be_limited_to(c)) is not None]
    candidates = [c for wanted in (_LAYOUT, _RENAME) for kind, c in kinds if kind == wanted]
    limitations: list[str] = []
    if len(candidates) > MAX_COMPARED_COMMITS:
        chosen = (f"{MAX_COMPARED_COMMITS} were compared, first those without renamed variables and then the most recent."
                  if any(kind == _RENAME for kind, _ in kinds) else f"the {MAX_COMPARED_COMMITS} most recent were compared.")
        limitations.append(f"{len(candidates)} commits may change only comments, layout or the names of local variables; {chosen}")
    found: set[str] = set()
    for change in candidates[:MAX_COMPARED_COMMITS]:
        try:
            if _same_code(repo, change):
                found.add(change.info.sha)
        except RepositoryUnavailable as ex:
            limitations.append(f"The files of commit {change.info.sha[:10]} could not be compared: {ex}")
    return frozenset(found), limitations


def _same_code(repo: RepositoryAdapter, change: CommitChange) -> bool:
    """Reads the files after the commit only. The version before follows from the diff, which is complete here."""
    parts = {path: s for s in sections(change.diff) if (path := _edited_file(s)) is not None}
    after = repo.read_files(change.info.sha, list(parts), MAX_FILE_BYTES)
    return all((new := after[p]) is not None and (old := before_text(s, new)) is not None and same_code(p, old, new) for p, s in parts.items())


def _may_be_limited_to(change: CommitChange) -> int | None:
    """
    Whether reading the files is worth it, and for what. The diff rules out most commits: those with more than one
    parent, with files added, deleted, renamed or in another language, and those whose changed lines hold different code.
    """
    files = set(change.info.files_changed)
    if change.truncated or len(change.info.parents) != 1 or not 0 < len(files) <= MAX_COMPARED_FILES:
        return None
    parts = sections(change.diff)
    edited = {path for s in parts if (path := _edited_file(s)) is not None}
    if edited != files or len(parts) != len(files):
        return None
    changed = [part for part in parts if not _hunks_may_match(part)]
    if not changed:
        return _LAYOUT
    return _RENAME if all(map(_may_rename_locals, changed)) else None


def _edited_file(section: str) -> str | None:
    """The file of a diff section that edits it in place, in a supported language. Any other header line rules it out."""
    header, separator, _ = section.partition("\n@@ ")
    first, _, rest = header.partition("\n")
    names = re.fullmatch(r"a/(.+) b/\1", first)
    if not separator or names is None or family(names.group(1)) is None:
        return None
    return names.group(1) if all(_HEADER_LINE.match(line.rstrip("\t")) for line in rest.split("\n")) else None


def _hunks_may_match(section: str) -> bool:
    python = section.partition("\n")[0].endswith(".py")
    return all(_code_text(old, python) == _code_text(new, python) for old, new in _hunk_sides(section))


def _hunk_sides(section: str) -> Iterator[tuple[str, str]]:
    """The lines of each hunk before and after the change."""
    for hunk in re.split(r"^@@ [^\n]*\n", section, flags=re.MULTILINE)[1:]:
        lines = hunk.split("\n")
        old, new = ("\n".join(line[1:] for line in lines if line[:1] in (" ", sign)) for sign in "-+")
        yield old, new


def _may_rename_locals(section: str) -> bool:
    """
    Whether a C# file may differ only in the names of local variables: in each hunk a replaced word is always replaced, and
    by the same other word, and each replaced word stands somewhere in the hunks where a declaration has its name.
    """
    if family(section.partition("\n")[0]) != CSHARP:
        return False
    renamed: set[str] = set()
    declared: set[str] = set()
    for old, new in _hunk_sides(section):
        before, after = (_TOKEN.findall(_without_comments(text)) for text in (old, new))
        if len(before) != len(after):
            return False
        pairs = set(zip(before, after, strict=True))
        replaced = {pair for pair in pairs if pair[0] != pair[1]}
        if not all(_WORD.fullmatch(word) for pair in replaced for word in pair):
            return False
        if not len(pairs) == len({a for a, _ in pairs}) == len({b for _, b in pairs}):
            return False
        renamed |= {a for a, _ in replaced}
        declared |= {name for left, name, right in zip(before, before[1:], before[2:], strict=False)
                     if right in "=;,)" and (left in ">]?," or _WORD.fullmatch(left))}
    return renamed <= declared


def _code_text(text: str, python: bool) -> str:
    """
    A rough reading of one side of a hunk without comments, quotes, brackets and white space, which formatters change.
    It may call different code equal, and the files are then compared; a comment whose start lies outside the hunk
    is read as code unless its lines start with "*", and the commit then counts as changing code.
    """
    if python:
        text = re.sub(r"#.*", "", text)
    else:
        text = _without_comments(text)
    return _IGNORED_TEXT.sub("", text)


def _without_comments(text: str) -> str:
    """One side of a C#, TypeScript or JavaScript hunk without its comments."""
    closed, opened = text.find("*/"), text.find("/*")
    if closed >= 0 and (opened < 0 or closed < opened):
        text = text[closed + 2:]
    return re.sub(r"/\*.*?(?:\*/|\Z)|//[^\n]*|^[^\S\n]*\*[^\n]*", "", text, flags=re.DOTALL | re.MULTILINE)


# ---- called by the failing code -------------------------------------------------------------------------------------


def called_by_suspects(repo: RepositoryAdapter, index: SymbolIndex, paths: Iterable[str], suspects: list[Symbol],
                       sources: dict[str, str | None], changes: list[CommitChange]) -> tuple[dict[str, list[CalledChange]], list[str]]:
    """
    For each commit, the changed declarations that the source of a suspect names, read at the head commit. A changed
    constant or table changes the functions next to it that read it, so it counts when the suspect names one of those.
    """
    scope = Scope(frozenset(paths), tuple(index.symbols))
    limitations: list[str] = []
    named: set[Key] = set()
    for symbol in suspects:
        named |= _references(symbol, sources.get(symbol.path), scope, limitations)
    changed = _changed_targets(repo, index.commit, scope, suspects, changes, limitations) if named else {}
    values = {t for found in changed.values() for t in found.changed if t.value and not t.keys & named}
    readers: dict[Target, str] = {}
    budget = MAX_READERS
    for path, found in changed.items():
        if wanted := [t for t in values if t.path == path]:
            functions = _named_functions(found.targets, named, scope)
            if len(functions) > budget:
                limitations.append(f"{path} has many functions the failing code may call; the constants read by {budget} of them were followed.")
            readers |= _value_readers(functions[:budget], wanted, found.text, scope, limitations)
            budget -= len(functions[:budget])
    result: dict[str, list[CalledChange]] = {}
    for change in changes:
        targets = [t for path, found in changed.items() for t in found.by_commit.get(change.info.sha, ())]
        result[change.info.sha] = [
            CalledChange(t.path, t.qualified_name, None if t.keys & named else readers[t]) for t in targets
            if (t.keys & named or t in readers) and not _overlaps_suspect(t, suspects)][:MAX_CALLED_NAMES]
    return result, limitations


@dataclass(frozen=True)
class _ChangedFile:
    """A file at the head commit, what it declares, and which of that each commit changed."""

    text: str
    targets: list[Target]
    by_commit: dict[str, list[Target]]

    @property
    def changed(self) -> set[Target]:
        return {t for found in self.by_commit.values() for t in found}


def _changed_targets(repo: RepositoryAdapter, head: str, scope: Scope, suspects: list[Symbol], changes: list[CommitChange],
                     limitations: list[str]) -> dict[str, _ChangedFile]:
    languages = {family(s.path) for s in suspects} - {None}
    files = sorted({p for c in changes for p in c.edits if p not in c.created and p in scope.paths and family(p) in languages})
    if len(files) > MAX_CALLED_FILES:
        limitations.append(f"The commits change {len(files)} files the failing code may call; the first {MAX_CALLED_FILES} were examined.")
        files = files[:MAX_CALLED_FILES]
    result: dict[str, _ChangedFile] = {}
    total = 0
    for path, text in (repo.read_files(head, files, MAX_FILE_BYTES) if files else {}).items():
        if text is None:
            continue
        total += len(text)
        if total > MAX_CALLED_CHARS:
            limitations.append(f"The commits change too much source to follow; {path} and the files after it were not examined.")
            break
        try:
            targets = _targets(path, text, scope)
            lines = TargetLines(targets, code_lines(path, text))
        except _UNREADABLE as ex:
            limitations.append(f"What the commits change in {path} could not be read ({type(ex).__name__}).")
            continue
        result[path] = _ChangedFile(text, targets, {
            c.info.sha: lines.changed(c.edits[path]) for c in changes if path in c.edits and path not in c.created})
    return result


def _named_functions(targets: list[Target], named: set[Key], scope: Scope) -> list[Symbol]:
    """The functions of one file that the failing code names."""
    wanted = {(t.path, t.qualified_name, t.start) for t in targets if t.keys & named and not t.value}
    return [s for s in scope.symbols if s.kind in _RUNS and (s.path, s.qualifiedName, s.startLine) in wanted]


def _value_readers(functions: list[Symbol], values: list[Target], text: str, scope: Scope, limitations: list[str]) -> dict[Target, str]:
    """The constants and tables read by the given functions of the same file, each with the first that reads it."""
    readers: dict[Target, str] = {}
    for function in functions:
        read = _references(function, text, scope, limitations)
        for value in values:
            if value.keys & read:
                readers.setdefault(value, function.qualifiedName)
    return readers


def called_summary(called: list[CalledChange]) -> str:
    """The sentences a commit's evidence says this in, or "" when there is nothing to say."""
    direct = list(dict.fromkeys(c.name for c in called if c.through is None))
    text = f" Changes {', '.join(direct)}, which the failing code calls." if direct else ""
    for c in called:
        if c.through is not None:
            text += f" Changes {c.name}, read by {c.through}, which the failing code calls."
    return text


def _overlaps_suspect(target: Target, suspects: list[Symbol]) -> bool:
    """Suspects, what is inside them and what they are inside. Those changes are reported as touching the suspect, or not at all."""
    return any(s.path == target.path and s.startLine <= target.end and target.start <= s.endLine for s in suspects)


def _references(symbol: Symbol, text: str | None, scope: Scope, limitations: list[str]) -> set[Key]:
    """What the source of a symbol names. Adds a limitation when it is nested too deeply, or in another way, to read."""
    language = family(symbol.path)
    if text is None or language is None:
        return set()
    try:
        if language == PYTHON:
            return references_python.references(symbol, text, scope)
        return (references_csharp if language == CSHARP else references_script).references(symbol, text, scope)
    except _UNREADABLE as ex:
        limitations.append(f"What {symbol.qualifiedName} calls could not be read from its source ({type(ex).__name__}).")
        return set()


def _targets(path: str, text: str, scope: Scope) -> list[Target]:
    language = family(path)
    if language == CSHARP:
        return references_csharp.targets(path, text, scope)
    return references_python.targets(path, text) if language == PYTHON else references_script.targets(path, text)
