"""TypeScript and JavaScript declarations and references, resolved through relative imports, require and declared types."""

from __future__ import annotations

import posixpath
from collections import defaultdict
from collections.abc import Iterator
from dataclasses import dataclass
from typing import Any

from hauntops_worker.analyzers.references import Key, Scope, Target, prefixes, without_duplicates
from hauntops_worker.analyzers.syntax import declarations, parse, text_of, walk
from hauntops_worker.contracts.generated.code_analysis_schema import Symbol

_CLASSES = frozenset({"class_declaration", "abstract_class_declaration"})
_DECLARATIONS = _CLASSES | {"function_declaration", "generator_function_declaration", "enum_declaration"}
_VARIABLES = frozenset({"lexical_declaration", "variable_declaration"})
_FUNCTIONS = frozenset({"function_declaration", "generator_function_declaration", "function_expression", "arrow_function",
                        "method_definition"})
_PATTERNS = {"required_parameter": "pattern", "optional_parameter": "pattern", "variable_declarator": "name",
             "catch_clause": "parameter", "for_in_statement": "left", "arrow_function": "parameter"}
_BOUND = frozenset({"identifier", "shorthand_property_identifier_pattern"})
_EXTENSIONS = (".ts", ".tsx", ".mts", ".cts", ".js", ".jsx", ".mjs", ".cjs")
_BUILT = (".js", ".jsx", ".mjs", ".cjs")  # TypeScript imports name the built file: "./rates.js" means rates.ts
_MODULE = "*"
_DEFAULT = "default"


@dataclass(frozen=True)
class _Binding:
    """What a module-level name stands for: a name in a repository file, the whole file ("*"), or a library (no path)."""

    path: str | None
    name: str


def targets(path: str, text: str) -> list[Target]:
    """Top-level functions, classes, enums and variables of a file, and the methods and fields of its classes."""
    root = parse(path, text)
    exported = _exported_names(root)
    found: list[Target] = []

    def add(name: str, node: Any) -> None:
        first, _, rest = name.partition(".")
        keys = {(path, name)} | {(path, f"{alias}.{rest}" if rest else alias) for alias in exported[first]}
        found.append(Target(path, name, frozenset(keys), node.start_point[0] + 1, node.end_point[0] + 1, _is_value(node)))

    for name, node in _top_level(root):
        add(name, node)
        if node.type in _CLASSES:
            for member in node.child_by_field_name("body").children:
                if member.type in ("method_definition", "public_field_definition"):
                    add(f"{name}.{text_of(member.child_by_field_name('name'))}", member)
    return without_duplicates(found)


def references(symbol: Symbol, text: str, scope: Scope) -> set[Key]:
    """Declarations the source of a symbol names. Names used only as types are not included: they do not exist at run time."""
    root = parse(symbol.path, text)
    node = declarations(root).get((symbol.startLine, symbol.endLine, symbol.name))
    return _Resolver(symbol.path, root, node, scope).all() if node is not None else set()


def _is_value(node: Any) -> bool:
    """A variable or field that does not hold a function."""
    if node.type not in ("variable_declarator", "public_field_definition"):
        return False
    value = node.child_by_field_name("value")
    return value is None or value.type not in _FUNCTIONS


def _statements(root: Any) -> Iterator[tuple[Any, bool]]:
    """Top-level statements without their "export", and whether each is the default export."""
    for node in root.children:
        if node.type == "export_statement":
            inner = node.child_by_field_name("declaration") or node.child_by_field_name("value")
            if inner is not None:
                yield inner, any(c.type == _DEFAULT for c in node.children)
        else:
            yield node, False


def _top_level(root: Any) -> Iterator[tuple[str, Any]]:
    for node, _ in _statements(root):
        if node.type in _DECLARATIONS:
            yield text_of(node.child_by_field_name("name")), node
        elif node.type in _VARIABLES:
            for declarator in node.children:
                name = declarator.child_by_field_name("name")
                if declarator.type == "variable_declarator" and name.type == "identifier" and _required(declarator) is None:
                    yield text_of(name), declarator


def _exported_names(root: Any) -> dict[str, set[str]]:
    """Other names a file exports its declarations under: default, "export { a as b }" and "module.exports = a"."""
    names: dict[str, set[str]] = defaultdict(set)
    for node, default in _statements(root):
        if default:
            names[text_of(node if node.type == "identifier" else node.child_by_field_name("name"))].add(_DEFAULT)
        elif node.type == "expression_statement" and node.children[0].type == "assignment_expression":
            left, right = (node.children[0].child_by_field_name(side) for side in ("left", "right"))
            if text_of(left) == "module.exports" and right.type == "identifier":
                names[text_of(right)].add(_DEFAULT)
    for node in root.children:
        if node.type == "export_statement" and node.child_by_field_name("source") is None:
            for item in walk(node):
                if item.type == "export_specifier" and (alias := item.child_by_field_name("alias")) is not None:
                    names[text_of(item.child_by_field_name("name"))].add(text_of(alias))
    return names


def _string(node: Any) -> str:
    return text_of(node)[1:-1]


def _required(declarator: Any) -> str | None:
    """The module in "const x = require('./x')"."""
    value = declarator.child_by_field_name("value")
    if value is None or value.type != "call_expression" or text_of(value.child_by_field_name("function")) != "require":
        return None
    arguments = [a for a in value.child_by_field_name("arguments").children if a.type == "string"]
    return _string(arguments[0]) if len(arguments) == 1 else None


def _bound(pattern: Any) -> set[str]:
    """Names a parameter or variable pattern binds."""
    return {text_of(n) for n in walk(pattern) if n.type in _BOUND}


def _type_name(node: Any) -> str | None:
    """The class or interface in ": Store"."""
    annotation = node.child_by_field_name("type")
    if annotation is None:
        return None
    named = [c for c in annotation.children if c.type != ":"]
    return text_of(named[0]) if len(named) == 1 and named[0].type == "type_identifier" else None


class _Resolver:
    def __init__(self, path: str, root: Any, node: Any, scope: Scope) -> None:
        self._path, self._scope, self._node = path, scope, node
        self._globals = self._module_names(root)
        around = list(self._ancestors(node))
        self._class = next((n for n in around if n.type in _CLASSES), None)
        functions = [n for n in around if n.type in _FUNCTIONS]
        self._locals = {name for f in (functions or [node]) for name in self._local_names(f)}
        self._types = self._local_types(node)
        self._fields = self._field_types()

    def all(self) -> set[Key]:
        found: set[Key] = set()
        for node in walk(self._node):
            if node.type == "this" and self._class is not None:
                found |= self._this_keys(self._members_of(node)[0])
            elif node.type in ("identifier", "shorthand_property_identifier"):
                found |= self._name_keys(node)
        return found

    @staticmethod
    def _ancestors(node: Any) -> Iterator[Any]:
        while node is not None:
            yield node
            node = node.parent

    # ---- names ----------------------------------------------------------------------------------------------------

    def _module_names(self, root: Any) -> dict[str, _Binding]:
        """Module-level names with one meaning."""
        found: dict[str, list[_Binding]] = defaultdict(list)
        for name, _ in _top_level(root):
            found[name].append(_Binding(self._path, name))
        for node, _ in _statements(root):
            if node.type == "import_statement":
                for name, binding in self._imports(node):
                    found[name].append(binding)
            elif node.type in _VARIABLES:
                for declarator in node.children:
                    if declarator.type == "variable_declarator" and (module := _required(declarator)) is not None:
                        for name, binding in self._requires(declarator.child_by_field_name("name"), self._file(module)):
                            found[name].append(binding)
        return {name: bindings[0] for name, bindings in found.items() if len(bindings) == 1}

    def _imports(self, node: Any) -> Iterator[tuple[str, _Binding]]:
        source = node.child_by_field_name("source")
        clause = next((c for c in node.children if c.type == "import_clause"), None)
        if source is None or clause is None:
            return
        path = self._file(_string(source))
        for child in clause.children:
            if child.type == "identifier":
                yield text_of(child), _Binding(path, _DEFAULT)
            elif child.type == "namespace_import":
                yield text_of(child.children[-1]), _Binding(path, _MODULE)
            elif child.type == "named_imports":
                for item in child.children:
                    if item.type == "import_specifier":
                        name = item.child_by_field_name("name")
                        yield text_of(item.child_by_field_name("alias") or name), _Binding(path, text_of(name))

    @staticmethod
    def _requires(pattern: Any, path: str | None) -> Iterator[tuple[str, _Binding]]:
        if pattern.type == "identifier":
            yield text_of(pattern), _Binding(path, _MODULE)
            return
        for item in pattern.children:
            if item.type == "shorthand_property_identifier_pattern":
                yield text_of(item), _Binding(path, text_of(item))
            elif item.type == "pair_pattern" and item.child_by_field_name("value").type == "identifier":
                yield text_of(item.child_by_field_name("value")), _Binding(path, text_of(item.child_by_field_name("key")))

    def _file(self, module: str) -> str | None:
        """The repository file of a relative import. Path aliases and packages are not followed."""
        if not module.startswith("."):
            return None
        stem = posixpath.normpath(posixpath.join(posixpath.dirname(self._path), module))
        options = [stem, *(stem + e for e in _EXTENSIONS), *(f"{stem}/index{e}" for e in _EXTENSIONS)]
        base, extension = posixpath.splitext(stem)
        if extension in _BUILT:
            options += [base + e for e in _EXTENSIONS]
        return next((o for o in options if o in self._scope.paths), None)

    @staticmethod
    def _local_names(function: Any) -> set[str]:
        """Names bound inside a function, which hide module names."""
        names: set[str] = set()
        for node in walk(function):
            pattern = node.child_by_field_name(_PATTERNS[node.type]) if node.type in _PATTERNS else None
            if pattern is not None:
                names |= _bound(pattern)
            elif node.type in _DECLARATIONS and node != function:
                names.add(text_of(node.child_by_field_name("name")))
        return names

    # ---- types ----------------------------------------------------------------------------------------------------

    def _keys(self, name: str | None, members: list[str]) -> set[Key]:
        """Keys of a module-level name and the members read from it."""
        binding = self._globals.get(name) if name else None
        if binding is None or binding.path is None:
            return set()
        if binding.name == _MODULE:
            return prefixes(binding.path, members) | {(binding.path, _DEFAULT)}
        return prefixes(binding.path, [binding.name, *members])

    def _class_of(self, node: Any) -> str | None:
        """The class of a variable, parameter or field: its declared type, or the class it is created from."""
        declared = _type_name(node)
        value = node.child_by_field_name("value")
        if declared or value is None or value.type != "new_expression":
            return declared
        constructor = value.child_by_field_name("constructor")
        return text_of(constructor) if constructor.type == "identifier" else None

    def _local_types(self, function: Any) -> dict[str, str | None]:
        """Classes of the names bound in the code. A name bound twice can hold either, so it has none."""
        found: dict[str, list[str | None]] = defaultdict(list)
        for node in walk(function):
            if node.type in ("required_parameter", "optional_parameter", "variable_declarator"):
                pattern = node.child_by_field_name(_PATTERNS[node.type])
                for name in _bound(pattern):
                    found[name].append(self._class_of(node) if pattern.type == "identifier" else None)
        return {name: classes[0] for name, classes in found.items() if len(classes) == 1}

    def _field_types(self) -> dict[str, str | None]:
        """Classes of the fields around the code, including fields declared by constructor parameters."""
        types: dict[str, str | None] = {}
        for member in self._class.child_by_field_name("body").children if self._class is not None else []:
            name = text_of(member.child_by_field_name("name"))
            if member.type == "public_field_definition":
                types[name] = self._class_of(member)
            elif member.type == "method_definition" and name == "constructor":
                for parameter in member.child_by_field_name("parameters").children:
                    if any(c.type in ("accessibility_modifier", "readonly") for c in parameter.children):
                        types[text_of(parameter.child_by_field_name("pattern"))] = self._class_of(parameter)
        return types

    # ---- expressions ------------------------------------------------------------------------------------------------

    @staticmethod
    def _members_of(node: Any) -> tuple[list[str], Any]:
        """The members read from an expression, and the whole expression: b, c for a.b.c."""
        names: list[str] = []
        while node.parent.type == "member_expression" and node.parent.child_by_field_name("object") == node:
            node = node.parent
            names.append(text_of(node.child_by_field_name("property")))
        return names, node

    def _this_keys(self, members: list[str]) -> set[Key]:
        if not members or self._class is None:
            return set()
        owner = text_of(self._class.child_by_field_name("name"))
        own = prefixes(self._path, [owner, *members]) - {(self._path, owner)}
        return own | self._instance_keys(self._fields.get(members[0]), members[1:])

    def _instance_keys(self, owner: str | None, members: list[str]) -> set[Key]:
        return self._keys(owner, members) - self._keys(owner, []) if members else set()

    def _name_keys(self, node: Any) -> set[Key]:
        name = text_of(node)
        members, whole = self._members_of(node)
        if name in self._locals:
            return self._instance_keys(self._types.get(name), members)
        keys = self._keys(name, members)
        if keys and whole.parent.type == "new_expression" and whole.parent.child_by_field_name("constructor") == whole:
            path, created = max(keys, key=lambda k: len(k[1]))
            keys = keys | {(path, f"{created}.constructor")}
        return keys
