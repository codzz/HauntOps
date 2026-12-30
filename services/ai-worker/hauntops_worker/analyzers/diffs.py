"""What a unified diff says about each file: where it was edited, which files it creates, and the version before it."""

from __future__ import annotations

import re
from collections.abc import Iterator
from dataclasses import dataclass

_HUNK = re.compile(r"^@@ -\d+(?:,(\d+))? \+(\d+)(?:,(\d+))? @@[^\n]*\n", re.MULTILINE)
_FILE = re.compile(r"^\+\+\+ b/(.+)$", re.MULTILINE)


@dataclass(frozen=True)
class Edit:
    """
    New-side lines an edit changes, and the lines it removed. Where lines were only removed, the range is
    (n, n - 1): it is empty, and overlaps a symbol only when the symbol has lines on both sides of the gap.
    """

    start: int
    end: int
    removed: tuple[str, ...] = ()
    added: bool = True


@dataclass(frozen=True)
class _Hunk:
    start: int  # first new-side line, or the line after the gap when the hunk only removes lines
    lines: tuple[str, ...]


def sections(diff: str) -> list[str]:
    """The part of a diff for each file, starting with the names of the file."""
    return [s for s in re.split(r"^diff --git ", diff, flags=re.MULTILINE) if s.strip()]


def edits(diff: str) -> dict[str, list[Edit]]:
    """The edits of each file that exists after the diff. The unchanged lines around an edit are left out."""
    found: dict[str, list[Edit]] = {}
    for section in sections(diff):
        if file := _FILE.search(section):
            path = file.group(1).strip()
            found[path] = [e for hunk in _hunks(section) for e in _hunk_edits(hunk, path.endswith(".py"))]
    return found


def changed_lines(diff: str) -> dict[str, list[tuple[int, int]]]:
    """New-side line ranges each file's edits change (see Edit)."""
    return {path: [(e.start, e.end) for e in found] for path, found in edits(diff).items()}


def added_files(diff: str) -> set[str]:
    """Files a diff creates. Every line of such a file is new, so it says nothing about what changed."""
    return {file.group(1).strip() for section in sections(diff)
            if (file := _FILE.search(section)) and re.search(r"^new file mode ", section, re.MULTILINE)}


def before_text(section: str, after: str) -> str | None:
    """
    The file before a diff section was applied, from the file after it. None when the two do not fit together. The
    line break at the end of the file is kept as it is after the change.
    """
    new = after.split("\n")
    old: list[str] = []
    position = 0
    for hunk in _hunks(section):
        kept = [line[1:] for line in hunk.lines if line[0] in " +"]
        first = hunk.start - 1
        if first < position or new[first:first + len(kept)] != kept:
            return None
        old += new[position:first] + [line[1:] for line in hunk.lines if line[0] in " -"]
        position = first + len(kept)
    return "\n".join(old + new[position:])


def _hunks(section: str) -> Iterator[_Hunk]:
    """The header's line counts say where a hunk ends, because a changed line can look like a header."""
    for m in _HUNK.finditer(section):
        old, start, new = int(m.group(1) or 1), int(m.group(2)), int(m.group(3) or 1)
        lines: list[str] = []
        first = start if new else start + 1  # an empty new side names the line before the gap
        for text in _lines_from(section, m.end()):
            if old <= 0 and new <= 0:
                break
            if text.startswith("\\"):  # "\ No newline at end of file"
                continue
            line = text or " "  # some tools drop the space of an empty unchanged line
            line = line if line[0] in "+-" else " " + line[1:]
            old, new = old - (line[0] != "+"), new - (line[0] != "-")
            lines.append(line)
        yield _Hunk(first, tuple(lines))


def _lines_from(text: str, position: int) -> Iterator[str]:
    while position <= len(text):
        end = text.find("\n", position)
        end = len(text) if end < 0 else end
        yield text[position:end]
        position = end + 1


def _hunk_edits(hunk: _Hunk, python: bool) -> Iterator[Edit]:
    removed: list[str] = []
    line = first = hunk.start  # first is where the current edit began
    for text in (*hunk.lines, " "):
        if text[0] == "-":
            removed.append(text[1:])
        elif text[0] == "+":
            line += 1
        else:
            if line > first:
                yield Edit(first, line - 1, tuple(removed))
            elif removed:
                # Python functions have no closing line, so an indented line removed right after one belonged to it.
                tail = python and removed[0][:1].isspace() and bool(removed[0].strip())
                yield Edit(first - tail, first - 1, tuple(removed), added=False)
            line += 1
            first, removed = line, []
