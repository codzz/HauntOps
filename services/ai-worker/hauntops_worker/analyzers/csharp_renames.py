"""
Whether two C# files that differ only in names differ only in the names of local variables.

True only when that is certain. A renamed name must be declared as a local in a method body and be used only in its
scope, and neither the old nor the new name may be left where it could mean something else: a field, an inherited member
or a type. Refused, because the name itself can reach the running program:

- An argument, an index, a list element, the target of a call and the source of a foreach. The method that is called may
  ask for the text of the expression (CallerArgumentExpression), and it can be in another file. Common functions of Math
  are the exception, on the assumption that "Math" is System.Math. Only another "Math" that the same file declares or
  gives a type as an alias is noticed.
- nameof, anonymous objects, tuples, lambdas (expression trees keep the names), queries and interpolated strings.

Refused, because it is not certain what the name means: a use before a dot ("Rate.Format" can mean a type when the local
has the name of its type, and the type can be in another file), "#if", names that are also keywords in some places, names with
"@" or an escape, top-level statements, and locals that a foreach, a pattern, "out" or a local function declares. Debug
symbols and the hidden fields of async methods and iterators do keep local names; only reflection shows those.
"""

from __future__ import annotations

import re
import unicodedata
from collections.abc import Iterator
from dataclasses import dataclass
from typing import Any

MAX_RENAMED_USES = 2000  # more are not compared, and count as a change

_METHODS = frozenset({"method_declaration", "constructor_declaration"})
_SCOPES = frozenset({"block", "switch_body", "for_statement", "using_statement"})
# The parts of each construct in which a local is only read or written. "" stands for a part the grammar does not name.
_STEPS: dict[str, frozenset[str]] = {kind: frozenset(parts) for kind, parts in {
    "block": [""], "local_declaration_statement": [""], "variable_declaration": [""], "variable_declarator": ["name", ""],
    "expression_statement": [""], "assignment_expression": ["left", "right"], "return_statement": [""], "yield_statement": [""],
    "throw_statement": [""], "if_statement": ["condition", "consequence", "alternative"], "while_statement": ["condition", "body"],
    "do_statement": ["condition", "body"], "for_statement": ["initializer", "condition", "update", "body"], "foreach_statement": ["body"],
    "switch_statement": ["value", "body"], "switch_body": [""], "switch_section": [""], "using_statement": ["", "body"], "lock_statement": [""],
    "try_statement": ["", "body"], "catch_clause": ["", "body"], "catch_filter_clause": [""], "finally_clause": [""], "checked_statement": [""],
    "parenthesized_expression": [""], "binary_expression": ["left", "right"], "prefix_unary_expression": [""], "postfix_unary_expression": [""],
    "conditional_expression": ["condition", "consequence", "alternative"], "checked_expression": [""], "await_expression": [""],
    "cast_expression": ["value"], "as_expression": ["left"], "is_expression": ["left"], "is_pattern_expression": ["expression"],
    "argument_list": [""], "argument": [""],
}.items()}
_MATH = re.compile(r"Math\s*\.\s*(?:Abs|Ceiling|Clamp|Floor|Max|Min|Pow|Round|Sign|Sqrt|Truncate)")
_IF = re.compile(r"^[^\S\n]*#[^\S\n]*(?:if|elif|else|endif)\b", re.MULTILINE)
_CONTEXTUAL = frozenset({
    "_", "add", "alias", "allows", "and", "args", "ascending", "async", "await", "by", "descending", "dynamic", "equals", "extension",
    "field", "file", "from", "get", "global", "group", "init", "into", "join", "let", "managed", "nameof", "nint", "not", "notnull", "nuint",
    "on", "or", "orderby", "partial", "record", "remove", "required", "scoped", "select", "set", "unmanaged", "union", "var", "when",
    "where", "with", "yield"})


@dataclass(frozen=True)
class _Place:
    """
    Where a node is: its kind, the method around it, the innermost scope, whether a local there is only read or written,
    and whether it is in an interpolated string.
    """

    kind: str
    method: tuple[int, int] | None = None
    scope: tuple[int, int] = (0, 0)
    plain: bool = False
    in_string: bool = False


@dataclass(frozen=True)
class _Name:
    """An identifier as written, and where."""

    text: str
    start: int
    field: str
    place: _Place  # of the node it is a part of

    @property
    def usable(self) -> bool:
        return self.place.plain and self.field in _STEPS.get(self.place.kind, ())

    @property
    def declares(self) -> bool:
        return self.place.kind == "variable_declarator" and self.field == "name"


def only_locals_renamed(before: Any, after: Any) -> bool:
    """
    Whether two C# syntax trees with the same structure, and the same tokens except for identifiers, differ only by a
    consistent renaming of local variables.
    """
    if _IF.search(before.text.decode("utf-8")) or _IF.search(after.text.decode("utf-8")):
        return False
    old, new = list(_names(before)), list(_names(after))
    if len(old) != len(new):
        return False
    renamed = [(o, n) for o, n in zip(old, new, strict=True) if o.text != n.text]
    if len(renamed) > MAX_RENAMED_USES or not all(o.usable and n.usable and o.place.method for o, n in renamed):
        return False
    if any(_meaning(name.text) != name.text or name.text in _CONTEXTUAL for pair in renamed for name in pair):
        return False
    if any("\\" in n.text or _is_other_math(n) for n in (*old, *new)):
        return False
    return _is_consistent(renamed) and _is_in_scope(renamed) and not _is_left_over(renamed, old, new)


def _is_consistent(renamed: list[tuple[_Name, _Name]]) -> bool:
    """One new name for each old name of a method, and the other way round."""
    pairs = {(o.place.method, o.text, n.text) for o, n in renamed}
    return len(pairs) == len({(m, o) for m, o, _ in pairs}) == len({(m, n) for m, _, n in pairs})


def _is_in_scope(renamed: list[tuple[_Name, _Name]]) -> bool:
    """Every renamed use lies in the scope of a local with that name."""
    scopes: dict[tuple[object, str], set[tuple[int, int]]] = {}
    for name, _ in renamed:
        if name.declares:
            scopes.setdefault((name.place.method, name.text), set()).add(name.place.scope)
    # Two locals of one name have separate scopes, so a use has at most one, and most are in the innermost one.
    return all(name.place.scope in found or any(start <= name.start < end for start, end in found)
               for name, _ in renamed for found in [scopes.get((name.place.method, name.text), set())])


def _is_left_over(renamed: list[tuple[_Name, _Name]], old: list[_Name], new: list[_Name]) -> bool:
    """Whether a new name was in the file before, or an old name is still in its method."""
    present = {_meaning(n.text) for n in old}
    remaining = {(n.place.method, _meaning(n.text)) for n in new}
    return any(n.text in present or (n.place.method, o.text) in remaining for o, n in renamed)


def _meaning(name: str) -> str:
    """The name the compiler sees: "@" is not part of it, and neither are the ways to write one character."""
    return "".join(c for c in unicodedata.normalize("NFC", name.removeprefix("@")) if unicodedata.category(c) != "Cf")


def _is_other_math(name: _Name) -> bool:
    return _meaning(name.text) == "Math" and not (name.place.kind == "member_access_expression" and name.field == "expression")


def _names(root: Any) -> Iterator[_Name]:
    """
    The identifiers of a tree in source order, each with its place. Words of interpolated strings are added to them, so that
    a name counts as present there however the string is read. A string inside another one is part of its words.
    """
    cursor = root.walk()
    places = [_Place(root.type)]
    while True:
        node, place, field = cursor.node, places[-1], cursor.field_name or ""
        if node.type == "identifier":
            yield _Name(node.text.decode("utf-8"), node.start_byte, field, place)
        elif node.type == "interpolated_string_expression" and not place.in_string:
            hidden = _Place(node.type, place.method, place.scope)
            for word in re.findall(r"[^\W\d]\w*", node.text.decode("utf-8")):
                yield _Name(word, node.start_byte, "", hidden)
        if cursor.goto_first_child():
            places.append(_inside(place, node, field))
            continue
        while not cursor.goto_next_sibling():
            if not cursor.goto_parent():
                return
            places.pop()


def _inside(parent: _Place, node: Any, field: str) -> _Place:
    """The place of the parts of a node."""
    here = (node.start_byte, node.end_byte)
    if node.type in _METHODS:
        return _Place(node.type, here)
    plain = parent.plain and field in _STEPS.get(parent.kind, ())
    if parent.kind in _METHODS:
        plain = field == "body" and node.type == "block"
    elif parent.kind == "invocation_expression":
        # The text of an argument reaches a method only if it asks for it, and these do not.
        plain = parent.plain and field == "arguments"
    if node.type == "invocation_expression":
        plain = plain and _MATH.fullmatch(node.child_by_field_name("function").text.decode("utf-8")) is not None
    in_string = parent.in_string or node.type == "interpolated_string_expression"
    return _Place(node.type, parent.method, here if node.type in _SCOPES else parent.scope, plain, in_string)
