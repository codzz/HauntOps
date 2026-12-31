"""
What a piece of code refers to directly, and which declarations a line range changes.

Names are resolved the way each language does it (imports, declared types, member access). A name that could mean
several declarations is left out, so an empty answer means "not known", never "nothing".
"""

from __future__ import annotations

from collections import Counter
from collections.abc import Iterable
from dataclasses import dataclass, field, replace
from functools import cached_property

from hauntops_worker.analyzers.code_lines import CodeLines
from hauntops_worker.analyzers.diffs import Edit
from hauntops_worker.contracts.generated.code_analysis_schema import Symbol

# What identifies a declaration: the file and the name inside it for Python and TypeScript, whose names belong to files,
# and "" with the full name for C#, whose names belong to namespaces.
Key = tuple[str, str]


@dataclass(frozen=True)
class Target:
    """A declaration that code elsewhere can refer to. Without keys, no reference can be tied to it for certain."""

    path: str
    qualified_name: str
    keys: frozenset[Key]
    start: int
    end: int
    value: bool = False  # a constant, table or field rather than something that runs


@dataclass(frozen=True)
class Scope:
    """What names can refer to in one repository version."""

    paths: frozenset[str]
    symbols: tuple[Symbol, ...] = field(default=())

    @cached_property
    def csharp_symbols(self) -> dict[str, list[Symbol]]:
        """The C# declarations of each file."""
        found: dict[str, list[Symbol]] = {}
        for s in self.symbols:
            if s.language == "C#":
                found.setdefault(s.path, []).append(s)
        return found

    @cached_property
    def csharp_names(self) -> Counter[str]:
        return Counter(s.qualifiedName for s in self.symbols if s.language == "C#")

    @cached_property
    def csharp_types(self) -> dict[str, set[str]]:
        """Full names of the C# types with each short name."""
        types: dict[str, set[str]] = {}
        for s in self.symbols:
            if s.language == "C#" and s.kind.value in ("class", "struct", "record", "interface", "enum"):
                types.setdefault(s.name, set()).add(s.qualifiedName)
        return types


def prefixes(path: str, names: Iterable[str]) -> set[Key]:
    """Keys of a member chain: A.b.c refers to A, to A.b and to A.b.c."""
    parts = list(names)
    return {(path, ".".join(parts[:i])) for i in range(1, len(parts) + 1)}


def without_duplicates(targets: list[Target]) -> list[Target]:
    """Targets of one file, where a key declared twice identifies neither declaration."""
    count = Counter(k for t in targets for k in t.keys)
    return [replace(t, keys=frozenset(k for k in t.keys if count[k] == 1)) for t in targets]


class TargetLines:
    """The innermost declaration on each line of a file, worked out once: a file can have thousands of both."""

    def __init__(self, targets: list[Target], lines: CodeLines) -> None:
        self._lines = lines
        self._on: dict[int, Target] = {}
        self._gap: dict[int, Target] = {}  # declarations around the gap before each line
        for t in sorted(targets, key=lambda t: (t.start - t.end, t.start)):  # the innermost is written last
            self._on.update(dict.fromkeys(range(t.start, t.end + 1), t))
            self._gap.update(dict.fromkeys(range(t.start + 1, t.end + 1), t))

    def changed(self, edits: list[Edit]) -> list[Target]:
        """
        Declarations whose code the edits change. A change in a method is not a change of its class, and lines that
        hold, or held, only comments, documentation or nothing change nothing.
        """
        found: dict[Target, None] = {}
        for edit in edits:
            removed = next((x for x in edit.removed if x.strip() and not x.strip().startswith(self._lines.comment)), None)
            around = self._replaced(edit, removed) if edit.added else self._removed(edit.end, removed)
            found.update(dict.fromkeys(t for t in around if t is not None))
        return list(found)

    def _replaced(self, edit: Edit, removed: str | None) -> list[Target | None]:
        """The lines with code count. Without any, code that was replaced by comments still changed what it was in."""
        lines = range(edit.start, edit.end + 1)
        if code := [n for n in lines if n in self._lines.code]:
            return [self._on.get(n) for n in code]
        others = [n for n in lines if n not in self._lines.prose]
        if removed is None or not others:
            return []
        ended = self._ended_before(edit.start, removed)
        return [ended] if ended is not None else [self._on.get(n) for n in others]

    def _removed(self, before: int, removed: str | None) -> list[Target | None]:
        """What had lines after the given one, unless those were part of a comment or a documentation string."""
        if removed is None or {before, before + 1} <= self._lines.prose:
            return []
        return [self._ended_before(before + 1, removed) or self._gap.get(before + 1)]

    def _ended_before(self, line: int, removed: str) -> Target | None:
        """
        A Python function ends at its last line of code, so a removed line below it belonged to it when it was indented
        further than the function.
        """
        if not self._lines.indents:
            return None
        last = next((n for n in range(line - 1, 0, -1) if n in self._lines.indents), 0)
        target = self._on.get(last)
        indent = len(removed) - len(removed.lstrip())
        return target if target is not None and indent > self._lines.indents.get(target.start, indent) else None
