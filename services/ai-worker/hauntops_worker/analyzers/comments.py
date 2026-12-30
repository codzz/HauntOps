"""
Which comments a tool may act on.

There are too many tools to list, so the question is asked the other way round: a comment counts as plain only when it
reads as a remark to people. Whatever is written like a setting, a command or a marker may be one, whoever reads it.
"""

from __future__ import annotations

import re

# Files in which comments hold the cells of a notebook, or commands to run between them.
_NOTEBOOK = re.compile(
    r"^#\s*(?:Databricks notebook source|COMMAND\s*-{3,}|MAGIC\b|DBTITLE\b|%%|In\s?\[[\d ]*\]|(?:jupyter|jupytext)\s*:)", re.MULTILINE)
_SCRIPT_OPEN, _SCRIPT_CLOSE = re.compile(r"# /// [\w-]+"), "# ///"  # PEP 723: settings of a single-file script
_CODING = re.compile(r"^[ \t\f]*#.*?coding[:=]")  # PEP 263

MAX_REMARK = 2000  # a longer line is not searched, and counts as one a tool may read
_MARKER = re.compile(r"^(?:///?|/\*\*?|#|\*(?!/))[ \t]*|[ \t]*\*/$")
_ONE_WORD = re.compile(r"(?:#|//|/\*+)\s*\w+\s*(?:\*/)?")  # a marker, such as the language of the text after /* GraphQL */
_RULER = re.compile(r"^([-=*~_#/])\1{3,}")
# "word:" and "word=" set something, except for the labels people give their remarks.
_SETTING = re.compile(
    r"^(?!https?:|(?:todo|fixme|hack|xxx|notes?|warning|examples?|see|returns?|e\.g\.|i\.e\.)\b)"
    r"[\w$.\-/]+(?:\([^)]*\)|\[[^\]]*\])?\s*[:=]", re.IGNORECASE)
_KEY = re.compile(r"\b[a-z]+[A-Z]\w*\s*[:=]")
_DOC_TAG = re.compile(r"^@(?:param|returns?|example|see|throws|deprecated|remarks|default|since|author|summary|description|todo)\b", re.IGNORECASE)
_TOOL = re.compile(
    r"@(?!link\b)[A-Za-z_]|#__|\w-+(?:ignore|disable|enable|expect|next-line)\b"
    r"|(?i:\bauto-?generated\b|^(?:code )?generated\b|\b(?:noqa|nosec|nosonar|nolint|nopmd|nosemgrep)\b)"
    r"|(?i:^(?:\w+ )?(?:ignore|skip|disable|enable|restore|begin|end)\b|^\w+ (?:on|off|start|stop)$)"
    r"|^css_\w|^(?:MAGIC|COMMAND|DBTITLE|globals?|exported|pragma|sourcery|pyre|region|endregion)\b"
    r"|\b(?:eslint|tslint|jshint|jslint|prettier|istanbul|webpack\w*|c8|v8|pylint|mypy|pyright|ruff|flake8|cython|cspell|codespell|ReSharper|Stryker)\b")


def is_notebook(text: str) -> bool:
    """Whether the comments of a Python file can be cells or commands of a notebook."""
    return _NOTEBOOK.search(text) is not None


def _script_blocks(text: str) -> list[str]:
    lines = text.split("\n")
    blocks, at = [], 0
    while at < len(lines):
        if _SCRIPT_OPEN.fullmatch(lines[at]):
            if _SCRIPT_CLOSE not in lines[at + 1:]:
                break  # no later block is closed either
            end = lines.index(_SCRIPT_CLOSE, at + 1)
            blocks.append("\n".join(lines[at:end + 1]))
            at = end
        at += 1
    return blocks


def fixed_lines(text: str) -> list[str]:
    """Comments that count because of where they are: script settings, and the interpreter and encoding at the top."""
    top = text.split("\n", 2)[:2]
    blocks = _script_blocks(text.replace("\r\n", "\n"))
    return [*blocks, *(line.strip() for line in top[:1] if line.startswith("#!")),
            *(f"{n} {line.strip()}" for n, line in enumerate(top) if _CODING.match(line))]


def may_be_read_by_a_tool(comment: str, csharp: bool = False) -> bool:
    """Whether a comment, markers included, could be anything but a remark. C# writes documentation as "/// <tag>"."""
    if _ONE_WORD.fullmatch(comment):
        return True
    return any(len(line) > MAX_REMARK or _reads_like_a_setting(line) for line in comment.splitlines()
               if not (csharp and re.match(r"\s*///\s*<", line)))


def _reads_like_a_setting(line: str) -> bool:
    text = line.strip()
    while (shorter := _MARKER.sub("", text, count=1).strip()) != text and not _RULER.match(text):
        text = shorter
    if _RULER.match(text):
        text = text.strip(text[0] + " ")
    if not text or _DOC_TAG.match(text):
        return False
    remark = text[0].isalnum() or text[0] in "\"'`(" or text.startswith("- ")
    return not remark or any(p.search(text) for p in (_SETTING, _KEY, _TOOL))
