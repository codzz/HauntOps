"""
Whether two versions of a source file are the same code once comments and layout, and in C# the names of local variables,
are ignored.

The answer is True only when that is certain. Text the parser cannot read, a language without a rule here, and any
change to a comment that a tool may act on all count as different code.
"""

from __future__ import annotations

import ast
import io
import re
import tokenize
from typing import Any

from hauntops_worker.analyzers.comments import fixed_lines, is_notebook, may_be_read_by_a_tool
from hauntops_worker.analyzers.csharp_renames import only_locals_renamed
from hauntops_worker.analyzers.syntax import CSHARP, PYTHON, family, parse, text_of

LAYOUT_TOKENS = frozenset({tokenize.COMMENT, tokenize.NL, tokenize.NEWLINE, tokenize.INDENT, tokenize.DEDENT, tokenize.ENDMARKER})

COMMENTS = frozenset({"comment", "documentation_comment"})
# Nodes compared as written, because white space or comment-like text inside them is part of the program.
_VERBATIM = frozenset({
    "string", "template_string", "regex", "jsx_element", "jsx_fragment",
    "string_literal", "verbatim_string_literal", "raw_string_literal", "interpolated_string_expression", "character_literal",
})
# JavaScript ends a statement at a line break after or before these words, so a line break beside them has a meaning.
_BREAK_AFTER = frozenset({"return", "throw", "break", "continue", "yield", "async", "get", "set", "static", "accessor", "abstract",
                          "declare", "readonly", "type", "interface", "namespace", "module", "let", "using", "await"})
_BREAK_BEFORE = frozenset({"++", "--", "=>", "!", "as", "satisfies"})


# Characters some languages end a line at, and some tools do not. Which comment or statement they end is not certain.
_UNUSUAL_BREAK = re.compile("\r(?!\n)|[\x0b\x0c\x85\u2028\u2029]")


def same_code(path: str, before: str, after: str) -> bool:
    """True when both versions of a file parse and differ only in comments, layout and the names of C# local variables."""
    language = family(path)
    if language is None or _UNUSUAL_BREAK.search(before) or _UNUSUAL_BREAK.search(after) or fixed_lines(before) != fixed_lines(after):
        return False
    if language == PYTHON and (is_notebook(before) or is_notebook(after)):
        return False
    try:
        if language == PYTHON:
            return _python_code(before) == _python_code(after)
        trees = parse(path, before), parse(path, after)
        first, second = (_tree_code(tree, text, language == CSHARP) for tree, text in zip(trees, (before, after), strict=True))
        if first is None or second is None:
            return False
        return first == second or (language == CSHARP and _without_names(first) == _without_names(second) and only_locals_renamed(*trees))
    except (SyntaxError, ValueError, RecursionError, MemoryError, tokenize.TokenError):
        return False  # one version cannot be read, so nothing is known about it


def _without_names(code: list[object]) -> list[object]:
    return ["identifier" if isinstance(part, tuple) and part[0] == "identifier" else part for part in code]


def _python_code(text: str) -> tuple[str, list[tuple[int, str]]]:
    """
    The syntax tree without positions, and the comments that tools may act on. Docstrings and annotations stay in the
    tree: a program can read both while it runs (command-line help, dataclass and pydantic fields).
    """
    pragmas: list[tuple[int, str]] = []
    position = 0
    for token in tokenize.generate_tokens(io.StringIO(text).readline):
        if token.type == tokenize.COMMENT and may_be_read_by_a_tool(token.string):
            pragmas.append((position, token.string.strip()))
        position += token.type not in LAYOUT_TOKENS
    return ast.dump(ast.parse(text)), pragmas


def _tree_code(root: Any, text: str, csharp: bool) -> list[object] | None:
    """The nested structure and leaf tokens of a file, C# preprocessor lines included, or None when it has syntax errors."""
    if root.has_error:
        return None
    code: list[object] = []
    source = text.encode("utf-8")
    end = 0  # end of the last token or comment
    last, last_end = "", 0  # the last token, and where it ends
    stack: list[Any] = [root]
    while stack:
        node = stack.pop()
        if node is None:
            code.append("end")
        elif node.type in COMMENTS:
            comment = text_of(node).strip()
            if may_be_read_by_a_tool(comment, csharp):
                code.append(("pragma", comment))
            code += _unparsed(source[end:node.start_byte])
            end = node.end_byte
        elif node.children and node.type not in _VERBATIM:
            code.append(node.type)
            stack += [None, *reversed(node.children)]
        else:
            token = text_of(node)
            code += _unparsed(source[end:node.start_byte])
            if not csharp and (last in _BREAK_AFTER or token in _BREAK_BEFORE):
                code.append(b"\n" in source[last_end:node.start_byte])
            code.append((node.type, token))
            end, last, last_end = node.end_byte, token, node.end_byte
    return [*code, *_unparsed(source[end:])]


def _unparsed(gap: bytes) -> list[object]:
    """Text between two tokens that the parser gave no node for. Only white space may be ignored."""
    return [gap.strip()] if gap.strip() else []
