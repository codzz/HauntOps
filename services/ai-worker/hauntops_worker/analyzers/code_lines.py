"""Which lines of a file hold code, and which only continue a comment or a documentation string."""

from __future__ import annotations

import ast
import io
import tokenize
from dataclasses import dataclass

from hauntops_worker.analyzers.equivalence import COMMENTS, LAYOUT_TOKENS
from hauntops_worker.analyzers.syntax import PYTHON, family, parse, walk

_DOCUMENTED = (ast.Module, ast.ClassDef, ast.FunctionDef, ast.AsyncFunctionDef)


@dataclass(frozen=True)
class CodeLines:
    code: frozenset[int]
    prose: frozenset[int]  # docstring lines, and lines of a comment after its first: what stood there before was no code either
    comment: tuple[str, ...]  # how a line that is only a comment can start
    indents: dict[int, int]  # how far each Python line with code or documentation is indented


def code_lines(path: str, text: str) -> CodeLines:
    """Raises what the Python parser raises on a file it cannot read."""
    if family(path) == PYTHON:
        return _python_lines(text)
    code: set[int] = set()
    prose: set[int] = set()
    for node in walk(parse(path, text)):
        if node.type in COMMENTS:
            prose.update(range(node.start_point[0] + 2, node.end_point[0] + 2))
        elif not node.children and node.parent.type not in COMMENTS:
            code.update(range(node.start_point[0] + 1, node.end_point[0] + 2))
    return CodeLines(frozenset(code), frozenset(prose - code), ("//", "/*", "*"), {})


def _python_lines(text: str) -> CodeLines:
    spans = []
    for node in ast.walk(ast.parse(text)):
        if isinstance(node, _DOCUMENTED) and ast.get_docstring(node, clean=False) is not None:
            doc = node.body[0]
            spans.append(((doc.lineno, doc.col_offset), (doc.end_lineno or doc.lineno, doc.end_col_offset or 0)))
    starts = {start: end for start, end in spans}
    code: set[int] = set()
    prose: set[int] = set()
    indents: dict[int, int] = {}
    end = (0, 0)  # where the current docstring ends
    for token in tokenize.generate_tokens(io.StringIO(text).readline):
        if token.type in LAYOUT_TOKENS:
            continue
        indents.setdefault(token.start[0], token.start[1])
        end = max(end, starts.get(token.start, end))
        (prose if token.start < end else code).update(range(token.start[0], token.end[0] + 1))
    return CodeLines(frozenset(code), frozenset(prose - code), ("#",), indents)
