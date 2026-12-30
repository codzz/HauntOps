"""C# declarations and references, resolved through namespaces, using directives, member access and declared types."""

from __future__ import annotations

import re
from collections.abc import Iterator
from typing import Any

from hauntops_worker.analyzers.references import Key, Scope, Target, without_duplicates
from hauntops_worker.analyzers.syntax import declarations, is_field, parse, text_of, walk
from hauntops_worker.contracts.generated.code_analysis_schema import Kind, Symbol

_TYPES = frozenset({"class_declaration", "struct_declaration", "record_declaration", "record_struct_declaration", "interface_declaration"})
_TYPE_KINDS = frozenset({Kind.class_, Kind.struct, Kind.record, Kind.interface, Kind.enum, Kind.type})
_EXTENSION = "extension "  # marks the key of an extension method, which is called on a value of another type
# Parents whose "name" is used, not declared.
_USES = frozenset({"member_access_expression", "member_binding_expression", "qualified_name", "alias_qualified_name", "generic_name",
                   "argument", "attribute", "attribute_argument", "name_colon"})
# Parents that give a member of something else a value: "Name = 1", with the name first.
_LABELLED = frozenset({"anonymous_object_creation_expression", "with_initializer"})


class _Names:
    """What type names stand for in one place: everything in the namespaces and types around it and in those it uses."""

    def __init__(self, scope: Scope, root: Any, owner: str) -> None:
        parts = owner.split(".")
        around = {".".join(parts[:i]) for i in range(len(parts) + 1)}
        used = {text_of(u).removeprefix("global").strip().removeprefix("using").rstrip(";").strip()
                for u in walk(root) if u.type == "using_directive"}
        self._scope, self.visible = scope, around | used

    def type(self, name: str | None) -> str | None:
        """
        The repository type a name stands for: the only one in a visible namespace. A type elsewhere is not guessed,
        because the name is then more likely to be a library's.
        """
        plain = re.sub(r"<.*>", "", name or "")
        known = self._scope.csharp_types.get(plain.rsplit(".", 1)[-1], set())
        visible = {k for k in known if k.endswith(plain) and k.removesuffix(plain).removesuffix(".") in self.visible}
        return next(iter(visible)) if len(visible) == 1 else None

    def identity(self, name: str) -> str:
        """The full name of a repository type, and any other type as written."""
        return self.type(name) or name


def targets(path: str, text: str, scope: Scope) -> list[Target]:
    """Types, methods, constructors, properties and fields. Overloads share a name, so they have no key."""
    root = parse(path, text)
    declared = declarations(root)
    names: dict[str, _Names] = {}
    found: list[Target] = []
    for s in scope.csharp_symbols.get(path, ()):
        node = declared.get((s.startLine, s.endLine, s.name))
        if s.kind == Kind.function or node is None:
            continue
        keys = {("", s.qualifiedName)}
        if s.kind == Kind.method and (extended := _extended_type(node)):
            owner = s.container or ""
            if owner not in names:
                names[owner] = _Names(scope, root, owner)
            keys.add(("", _extension_key(owner.rpartition(".")[0], s.name, names[owner].identity(extended))))
        unique = scope.csharp_names[s.qualifiedName] == 1
        found.append(Target(path, s.qualifiedName, frozenset(keys if unique else ()), s.startLine, s.endLine))
        for field, name in _fields(node) if s.kind in _TYPE_KINDS else ():
            qualified = f"{s.qualifiedName}.{name}"
            found.append(Target(path, qualified, frozenset({("", qualified)}), field.start_point[0] + 1, field.end_point[0] + 1, value=True))
    return without_duplicates(found)


def references(symbol: Symbol, text: str, scope: Scope) -> set[Key]:
    """Declarations the source of a symbol names."""
    root = parse(symbol.path, text)
    node = declarations(root).get((symbol.startLine, symbol.endLine, symbol.name))
    return _Resolver(symbol, root, node, scope).all() if node is not None else set()


def _extension_key(namespace: str, method: str, extended: str) -> str:
    return f"{_EXTENSION}{namespace}.{method}({extended})"


def _extended_type(method: Any) -> str | None:
    """The type of the "this" parameter of an extension method."""
    parameters = method.child_by_field_name("parameters")
    first = next((p for p in parameters.children if p.type == "parameter"), None)
    if first is None or not any(text_of(c) == "this" for c in first.children):
        return None
    return _type_name(first.child_by_field_name("type"))


def _fields(owner: Any) -> Iterator[tuple[Any, str]]:
    """The fields of a type, one by one: "int a, b;" declares two."""
    body = owner.child_by_field_name("body")
    for member in body.children if body is not None else []:
        if member.type == "field_declaration":
            yield from ((member, text_of(d.child_by_field_name("name"))) for d in _declarators(member))


def _declarators(member: Any) -> Iterator[Any]:
    for declaration in member.children:
        if declaration.type == "variable_declaration":
            yield from (d for d in declaration.children if d.type == "variable_declarator")


def _type_name(node: Any) -> str | None:
    """A type as written, without "?" and white space. None when the code does not say it, as with "var"."""
    if node is None or node.type == "implicit_type":
        return None
    return re.sub(r"\s+|\?$|^global::", "", text_of(node)) or None


def _variable_type(declarator: Any) -> str | None:
    """The declared type of a variable or field, or the type it is created from."""
    if declared := _type_name(declarator.parent.child_by_field_name("type")):
        return declared
    return next((_type_name(c.child_by_field_name("type")) for c in declarator.children if c.type == "object_creation_expression"), None)


def _bound_names(root: Any) -> dict[str, str | None]:
    """
    Every name declared under a node (parameters, variables, patterns, queries, local functions), with its type when the
    code says it. A name declared twice has none.
    """
    found: dict[str, str | None] = {}
    for node in walk(root):
        kind = node.type
        if kind == "implicit_parameter":
            names = [node]
        elif kind in _USES:
            continue
        else:
            names = [c for i, c in enumerate(node.children) if c.type == "identifier" and node.field_name_for_child(i) == "name"]
        if kind == "foreach_statement" and (left := node.child_by_field_name("left")).type == "identifier":
            names = [left]
        for name in map(text_of, names):
            declared = _variable_type(node) if kind == "variable_declarator" else (
                _type_name(node.child_by_field_name("type")) if kind in ("parameter", "foreach_statement") else None)
            found[name] = None if name in found else declared
    return found


def _labels(root: Any) -> set[int]:
    """Nodes that name something without reading it: members given a value, jump labels, and all of nameof(...)."""
    found: set[int] = set()
    for node in walk(root):
        if node.type in _LABELLED:
            found |= {a.id for a, b in zip(node.children, node.children[1:], strict=False) if a.type == "identifier" and b.type == "="}
        elif node.type in ("labeled_statement", "goto_statement"):
            found |= {c.id for c in node.children if c.type == "identifier"}
        elif node.type == "invocation_expression" and text_of(node.child_by_field_name("function")) == "nameof":
            found |= {n.id for n in walk(node)}
    return found


class _Resolver:
    def __init__(self, symbol: Symbol, root: Any, node: Any, scope: Scope) -> None:
        self._node = node
        self._owner = (symbol.qualifiedName if symbol.kind in _TYPE_KINDS else symbol.container) or ""
        self._names = _Names(scope, root, self._owner)
        self._repository_types = {name for names in scope.csharp_types.values() for name in names}
        parts = self._owner.split(".")
        self._owners = [".".join(parts[:i]) for i in range(len(parts), 0, -1) if scope.csharp_names[".".join(parts[:i])]]
        self._locals = _bound_names(node)
        self._members = self._member_types(node)
        self._labels = _labels(node)

    def all(self) -> set[Key]:
        found: set[str] = set()
        for node in walk(self._node):
            if node.id in self._labels:
                continue
            if node.type == "member_access_expression":
                found |= self._access(node.child_by_field_name("expression"), text_of(node.child_by_field_name("name")))
            elif node.type == "member_binding_expression":
                found |= self._access(self._condition(node), text_of(node.child_by_field_name("name")))
            elif node.type == "object_creation_expression":
                if created := self._names.type(_type_name(node.child_by_field_name("type"))):
                    found |= {created, f"{created}..ctor"}
            elif node.type == "identifier":
                found |= self._name(node)
        return {("", name) for name in found}

    @staticmethod
    def _member_types(node: Any) -> dict[str, str | None]:
        """Types of the fields, properties and primary constructor parameters of the type around the code."""
        while node is not None and node.type not in _TYPES:
            node = node.parent
        types: dict[str, str | None] = {}
        for part in node.children if node is not None else ():
            if part.type == "parameter_list":
                types |= _bound_names(part)
            for member in part.children if part.type == "declaration_list" else ():
                if member.type == "field_declaration":
                    types |= {text_of(d.child_by_field_name("name")): _variable_type(d) for d in _declarators(member)}
                elif member.type == "property_declaration":
                    types[text_of(member.child_by_field_name("name"))] = _type_name(member.child_by_field_name("type"))
        return types

    def _access(self, receiver: Any, member: str) -> set[str]:
        """The member an access reads: one of the receiver's type, or an extension method for exactly that type."""
        name = member.split("<", 1)[0]
        owner = self._receiver(receiver)
        if owner is None:
            return set()
        found = {_extension_key(namespace, name, owner) for namespace in self._names.visible}
        return found | {f"{owner}.{name}"} if owner in self._repository_types else found

    def _receiver(self, node: Any) -> str | None:
        """The type of the value or type before the dot, when the code says it."""
        if node is None:
            return None
        if node.type == "this":
            return self._owner
        if node.type == "object_creation_expression":
            return self._identity(_type_name(node.child_by_field_name("type")))
        if node.type == "identifier":
            name = text_of(node)
            for declared in (self._locals, self._members):
                if name in declared:
                    return self._identity(declared[name])
            return self._names.type(name)
        if node.type == "member_access_expression":
            if text_of(node.child_by_field_name("expression")) == "this":
                return self._identity(self._members.get(text_of(node.child_by_field_name("name"))))
            return self._names.type(_type_name(node))
        return None

    def _identity(self, name: str | None) -> str | None:
        return self._names.identity(name) if name else None

    @staticmethod
    def _condition(node: Any) -> Any | None:
        """The value before "?." of a member binding."""
        while node is not None and node.type != "conditional_access_expression":
            node = node.parent
        return node.child_by_field_name("condition") if node is not None else None

    def _name(self, node: Any) -> set[str]:
        """A name on its own: a member of the types around the code, or a type."""
        name = text_of(node)
        if name in self._locals or self._is_label(node):
            return set()
        named = self._names.type(name)
        types = {named} if named is not None else set()
        if any(is_field(node, field) for field in ("type", "returns")):
            return types
        return types | {f"{owner}.{name}" for owner in self._owners}

    @staticmethod
    def _is_label(node: Any) -> bool:
        """Names that belong to something else: the member after a dot, a named argument, a member set by an initializer."""
        parent = node.parent
        if parent.type in ("subpattern", "name_colon") or (parent.type == "assignment_expression" and is_field(node, "left")
                                                             and parent.parent.type == "initializer_expression"):
            return True
        if parent.type == "generic_name":
            node, parent = parent, parent.parent
        return is_field(node, "name")
