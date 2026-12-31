"""Python declarations and references, resolved through imports, attribute access and declared types."""

from __future__ import annotations

import ast
import posixpath
from collections import defaultdict
from collections.abc import Iterator, Sequence
from dataclasses import dataclass

from hauntops_worker.analyzers.python_ast import _module_name
from hauntops_worker.analyzers.references import Key, Scope, Target, prefixes, without_duplicates
from hauntops_worker.contracts.generated.code_analysis_schema import Symbol

_FUNCTIONS = (ast.FunctionDef, ast.AsyncFunctionDef)


@dataclass(frozen=True)
class _Binding:
    """What a module-level name stands for: a declaration of this file, or a dotted name that was imported."""

    dotted: tuple[str, ...]
    imported: bool
    base: str | None = None  # directory a relative import starts from


def targets(path: str, text: str) -> list[Target]:
    """Functions, classes, methods, and assigned names of a module and its classes."""
    module = _module_name(path)
    found: list[Target] = []

    def add(name: str, node: ast.stmt, value: bool = False) -> None:
        found.append(Target(path, f"{module}.{name}" if module else name, frozenset({(path, name)}),
                            node.lineno, node.end_lineno or node.lineno, value))

    def visit(body: list[ast.stmt], prefix: str) -> None:
        for node in _statements(body):
            if isinstance(node, (*_FUNCTIONS, ast.ClassDef)):
                add(prefix + node.name, node)
            if isinstance(node, ast.ClassDef):
                visit(node.body, f"{prefix}{node.name}.")
            for name in _assigned(node):
                add(prefix + name, node, value=True)

    visit(ast.parse(text).body, "")
    return without_duplicates(found)


def references(symbol: Symbol, text: str, scope: Scope) -> set[Key]:
    """Declarations the source of a symbol names."""
    tree = ast.parse(text)
    owners = _find(tree, symbol)
    return _Resolver(symbol.path, tree, owners, scope).all() if owners else set()


def _statements(body: list[ast.stmt]) -> Iterator[ast.stmt]:
    """Statements of a block, including those under if, try and with, but not those of nested functions or classes."""
    for node in body:
        yield node
        if not isinstance(node, (*_FUNCTIONS, ast.ClassDef)):
            for child in ast.iter_child_nodes(node):
                if isinstance(child, ast.stmt):
                    yield from _statements([child])
                elif isinstance(child, (ast.ExceptHandler, ast.match_case)):
                    yield from _statements(child.body)


def _assigned(node: ast.stmt) -> list[str]:
    if isinstance(node, ast.Assign):
        return [t.id for t in node.targets if isinstance(t, ast.Name)]
    return [node.target.id] if isinstance(node, ast.AnnAssign) and isinstance(node.target, ast.Name) else []


def _find(tree: ast.Module, symbol: Symbol) -> list[ast.AST]:
    """The declaration of a symbol, preceded by the functions and classes around it."""
    def search(node: ast.AST, owners: list[ast.AST]) -> list[ast.AST]:
        for child in ast.iter_child_nodes(node):
            declares = isinstance(child, (*_FUNCTIONS, ast.ClassDef))
            here = [*owners, child] if declares else owners
            if isinstance(child, (*_FUNCTIONS, ast.ClassDef)) and child.lineno == symbol.startLine and child.name == symbol.name:
                return here
            if result := search(child, here):
                return result
        return []
    return search(tree, [])


def _chain(node: ast.AST) -> list[str]:
    """["a", "b", "c"] for a.b.c, or [] when the expression does not start with a name."""
    names: list[str] = []
    while isinstance(node, ast.Attribute):
        names.append(node.attr)
        node = node.value
    return [node.id, *reversed(names)] if isinstance(node, ast.Name) else []


def _annotated(node: ast.AST | None) -> list[str]:
    """The class an annotation names. None is ignored in "Store | None"."""
    if isinstance(node, ast.BinOp) and isinstance(node.op, ast.BitOr):
        sides = [s for s in (node.left, node.right) if not (isinstance(s, ast.Constant) and s.value is None)]
        return _annotated(sides[0]) if len(sides) == 1 else []
    return _chain(node) if node is not None else []


def _imports(node: ast.stmt, path: str) -> dict[str, _Binding]:
    if isinstance(node, ast.Import):
        return {a.asname or a.name.split(".")[0]: _Binding(tuple(a.name.split(".") if a.asname else a.name.split(".")[:1]), True)
                for a in node.names}
    if not isinstance(node, ast.ImportFrom):
        return {}
    base = None
    if node.level:
        base = posixpath.dirname(path)
        for _ in range(node.level - 1):
            base = posixpath.dirname(base)
    module = node.module.split(".") if node.module else []
    return {a.asname or a.name: _Binding((*module, a.name), True, base) for a in node.names if a.name != "*"}


class _Resolver:
    def __init__(self, path: str, tree: ast.Module, owners: list[ast.AST], scope: Scope) -> None:
        self._path, self._scope, self._node = path, scope, owners[-1]
        self._globals = self._module_names(tree)
        classes = [i for i, o in enumerate(owners) if isinstance(o, ast.ClassDef)]
        # A class only owns the functions directly in it; "self" reaches functions nested in those.
        self._class = owners[classes[-1]] if classes else None
        self._class_name = ".".join(o.name for o in owners[:classes[-1] + 1]) if classes else ""  # type: ignore[attr-defined]
        functions = [o for o in owners if isinstance(o, _FUNCTIONS)]
        self._locals = self._local_names(functions or [self._node])
        self._types = self._local_types(functions[-1]) if functions else {}
        self._fields = self._field_types()

    def all(self) -> set[Key]:
        found: set[Key] = set()
        for node in ast.walk(self._node):
            if isinstance(node, (ast.Name, ast.Attribute)) and isinstance(node.ctx, ast.Load):
                found |= self._chain_keys(node)
            if isinstance(node, ast.Call) and (key := self._full_key(node.func)):
                found.add((key[0], f"{key[1]}.__init__"))  # calling a class runs its constructor
        return found

    # ---- names ----------------------------------------------------------------------------------------------------

    def _module_names(self, tree: ast.Module) -> dict[str, _Binding]:
        """Module-level names with one meaning. A name bound twice can be either, so it is left out."""
        found: dict[str, list[_Binding]] = defaultdict(list)
        for node in _statements(tree.body):
            for name, binding in _imports(node, self._path).items():
                found[name].append(binding)
            names = [node.name] if isinstance(node, (*_FUNCTIONS, ast.ClassDef)) else _assigned(node)
            for name in names:
                found[name].append(_Binding((name,), False))
        return {name: bindings[0] for name, bindings in found.items() if len(set(bindings)) == 1}

    def _local_names(self, functions: Sequence[ast.AST]) -> set[str]:
        """Names the functions around the code bind themselves. They hide module names, except for their own imports."""
        names: set[str] = set()
        shared: set[str] = set()
        for function in functions:
            for node in ast.walk(function):
                if isinstance(node, ast.arg):
                    names.add(node.arg)
                elif isinstance(node, ast.Name) and not isinstance(node.ctx, ast.Load):
                    names.add(node.id)
                elif isinstance(node, (*_FUNCTIONS, ast.ClassDef)) and node is not functions[0]:
                    names.add(node.name)
                elif isinstance(node, ast.ExceptHandler) and node.name:
                    names.add(node.name)
                elif isinstance(node, (ast.MatchAs, ast.MatchStar)) and node.name:
                    names.add(node.name)
                elif isinstance(node, ast.Global):
                    shared.update(node.names)
                elif isinstance(node, (ast.Import, ast.ImportFrom)):
                    self._globals = {**self._globals, **_imports(node, self._path)}
        return names - shared

    def _global_key(self, chain: list[str]) -> Key | None:
        """The declaration a chain names in full at module level."""
        keys = self._global_keys(chain)
        return max(keys, key=lambda k: len(k[1])) if keys else None

    def _global_keys(self, chain: list[str]) -> set[Key]:
        binding = self._globals.get(chain[0]) if chain else None
        if binding is None:
            return set()
        if not binding.imported:
            return prefixes(self._path, chain)
        return self._locate([*binding.dotted, *chain[1:]], binding.base)

    def _locate(self, dotted: list[str], base: str | None) -> set[Key]:
        """
        The repository file and member of an imported name. Python finds modules under a root folder; the roots tried
        are the folders above the importing file that are not packages. Two matches leave the name unresolved.
        """
        folder, roots = posixpath.dirname(self._path), []
        while base is None:
            if posixpath.join(folder, "__init__.py") not in self._scope.paths:
                roots.append(folder)
            if not folder:
                break
            folder = posixpath.dirname(folder)
        for size in range(len(dotted), 0, -1):
            files = {f for root in (roots if base is None else [base]) if (f := self._module_file(root, dotted[:size]))}
            if files:
                return prefixes(files.pop(), dotted[size:]) if len(files) == 1 else set()
        if base is not None:
            return prefixes(package, dotted) if (package := self._module_file(base, [])) else set()
        return set()

    def _module_file(self, root: str, module: list[str]) -> str | None:
        stem = posixpath.join(root, *module)
        options = [f"{stem}.py"] if module else []
        return next((f for f in [posixpath.join(stem, "__init__.py"), *options] if f in self._scope.paths), None)

    # ---- types ----------------------------------------------------------------------------------------------------

    def _local_types(self, function: ast.AST) -> dict[str, Key]:
        """Classes of parameters with an annotation, and of variables assigned once, from a call to the class."""
        assert isinstance(function, _FUNCTIONS)
        stores: dict[str, int] = defaultdict(int)
        types: dict[str, Key] = {}
        for node in ast.walk(function):
            if isinstance(node, ast.arg):
                stores[node.arg] += 1
                if key := self._global_key(_annotated(node.annotation)):
                    types[node.arg] = key
            elif isinstance(node, ast.Name) and not isinstance(node.ctx, ast.Load):
                stores[node.id] += 1
            elif isinstance(node, ast.Assign) and isinstance(node.value, ast.Call):
                key = self._global_key(_chain(node.value.func))
                types.update({name: key for name in _assigned(node) if key})
            elif isinstance(node, ast.AnnAssign) and isinstance(node.target, ast.Name):
                if key := self._global_key(_annotated(node.annotation)):
                    types[node.target.id] = key
        return {name: key for name, key in types.items() if stores[name] == 1}

    def _field_types(self) -> dict[str, Key]:
        """Classes of the fields of the class around the code: annotated in it, or set once from a known value."""
        if not isinstance(self._class, ast.ClassDef):
            return {}
        found: dict[str, set[Key | None]] = defaultdict(set)
        for statement in self._class.body:
            if isinstance(statement, ast.AnnAssign) and isinstance(statement.target, ast.Name):
                found[statement.target.id].add(self._global_key(_annotated(statement.annotation)))
            if not isinstance(statement, _FUNCTIONS):
                continue
            types = self._local_types(statement)
            for node in ast.walk(statement):
                if not isinstance(node, (ast.Assign, ast.AnnAssign)):
                    continue
                for target in node.targets if isinstance(node, ast.Assign) else [node.target]:
                    chain = _chain(target)
                    if len(chain) == 2 and chain[0] == "self":
                        found[chain[1]].add(self._value_type(node, types))
        return {name: key for name, keys in found.items() if len(keys) == 1 and (key := next(iter(keys)))}

    def _value_type(self, node: ast.Assign | ast.AnnAssign, types: dict[str, Key]) -> Key | None:
        if isinstance(node, ast.AnnAssign):
            return self._global_key(_annotated(node.annotation))
        if isinstance(node.value, ast.Name):
            return types.get(node.value.id)
        return self._global_key(_chain(node.value.func)) if isinstance(node.value, ast.Call) else None

    # ---- expressions ------------------------------------------------------------------------------------------------

    def _chain_keys(self, node: ast.AST) -> set[Key]:
        chain = _chain(node)
        if not chain:
            return self._call_member(node)
        name, rest = chain[0], chain[1:]
        if name in ("self", "cls") and self._class_name:
            if not rest:
                return set()
            own = {k for k in prefixes(self._path, [self._class_name, *rest]) if k[1] != self._class_name}
            return own | self._members(self._fields.get(rest[0]), rest[1:])
        if name in self._locals:
            return self._members(self._types.get(name), rest)
        return self._global_keys(chain)

    def _call_member(self, node: ast.AST) -> set[Key]:
        """Store(...).find: a member of the class that was just called."""
        if isinstance(node, ast.Attribute) and isinstance(node.value, ast.Call):
            return self._members(self._full_key(node.value.func), [node.attr])
        return set()

    def _full_key(self, node: ast.AST) -> Key | None:
        keys = self._chain_keys(node) if _chain(node) else set()
        return max(keys, key=lambda k: len(k[1])) if keys else None

    @staticmethod
    def _members(owner: Key | None, names: list[str]) -> set[Key]:
        return prefixes(owner[0], [owner[1], *names]) - {owner} if owner and names else set()
