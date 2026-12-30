"""Syntax trees for the languages whose code is compared or followed across files (parsing only, nothing is run)."""

from __future__ import annotations

from collections.abc import Iterator
from pathlib import PurePosixPath
from typing import Any

import tree_sitter
import tree_sitter_c_sharp
import tree_sitter_typescript

_CSHARP = tree_sitter.Language(tree_sitter_c_sharp.language())
_TS = tree_sitter.Language(tree_sitter_typescript.language_typescript())
_TSX = tree_sitter.Language(tree_sitter_typescript.language_tsx())
_GRAMMARS = {".cs": _CSHARP, ".ts": _TS, ".mts": _TS, ".cts": _TS,
             ".tsx": _TSX, ".js": _TSX, ".jsx": _TSX, ".mjs": _TSX, ".cjs": _TSX}

PYTHON = "Python"
CSHARP = "C#"
SCRIPT = "TypeScript/JavaScript"


def family(path: str) -> str | None:
    """The language of a file. TypeScript and JavaScript are one: they import each other. None when not supported."""
    suffix = PurePosixPath(path).suffix.lower()
    if suffix == ".py":
        return PYTHON
    if suffix == ".cs":
        return CSHARP
    return SCRIPT if suffix in _GRAMMARS else None


def parse(path: str, text: str) -> Any:
    """Root node of a C#, TypeScript or JavaScript file."""
    return tree_sitter.Parser(_GRAMMARS[PurePosixPath(path).suffix.lower()]).parse(text.encode("utf-8")).root_node


def text_of(node: Any) -> str:
    return node.text.decode("utf-8", "replace") if node is not None and node.text is not None else ""


def walk(root: Any) -> Iterator[Any]:
    """Every node under and including root, parents first, in source order."""
    stack = [root]
    while stack:
        node = stack.pop()
        yield node
        stack.extend(reversed(node.children))


def is_field(node: Any, field: str) -> bool:
    """Whether a node is the named field of its parent."""
    parent = node.parent
    return parent is not None and parent.child_by_field_name(field) == node


def declarations(root: Any) -> dict[tuple[int, int, str], Any]:
    """The first declaration with each name on the same lines (1-based). Ask once per file: this visits all of it."""
    found: dict[tuple[int, int, str], Any] = {}
    for node in walk(root):
        if (name := node.child_by_field_name("name")) is not None:
            found.setdefault((node.start_point[0] + 1, node.end_point[0] + 1, text_of(name)), node)
    return found
