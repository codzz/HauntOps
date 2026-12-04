"""C# and TypeScript analyzers built on Tree-sitter grammars (parsing only, nothing is compiled or run)."""

from __future__ import annotations

import re
from collections.abc import Callable
from importlib.metadata import version
from typing import Any

import tree_sitter
import tree_sitter_c_sharp
import tree_sitter_typescript

from hauntops_worker.analyzers.base import frame
from hauntops_worker.contracts.generated.code_analysis_schema import Kind, StackFrame, Symbol

# Declaration node type -> symbol kind. Only nodes with a "name" field are recorded.
_CSHARP_KINDS = {
    "class_declaration": Kind.class_, "struct_declaration": Kind.struct, "record_declaration": Kind.record,
    "record_struct_declaration": Kind.record, "interface_declaration": Kind.interface, "enum_declaration": Kind.enum,
    "delegate_declaration": Kind.type, "method_declaration": Kind.method, "constructor_declaration": Kind.constructor,
    "property_declaration": Kind.property, "local_function_statement": Kind.function,
}
_CSHARP_TYPES = {"class_declaration", "struct_declaration", "record_declaration", "record_struct_declaration", "interface_declaration"}

_TS_KINDS = {
    "function_declaration": Kind.function, "generator_function_declaration": Kind.function,
    "class_declaration": Kind.class_, "abstract_class_declaration": Kind.class_, "method_definition": Kind.method,
    "interface_declaration": Kind.interface, "enum_declaration": Kind.enum, "type_alias_declaration": Kind.type,
}
_TS_TYPES = {"class_declaration", "abstract_class_declaration", "interface_declaration"}
_TS_FUNCTION_VALUES = {"arrow_function", "function_expression", "function"}

# at Billing.Invoices.InvoiceBuilder.Build(Invoice invoice) in /src/Billing/InvoiceBuilder.cs:line 23
_CSHARP_FRAME = re.compile(
    r"\bat\s+(?P<symbol>[A-Za-z_][\w.`<>\[\],]*?)\((?P<args>[^()\n]*)\)(?:\s+in\s+(?P<path>[^\n]+?\.cs):line\s+(?P<line>\d+))?")
# at createOrder (/app/src/orders.ts:42:13)   or   at /app/src/orders.ts:42:13
_TS_FRAME = re.compile(
    r"\bat\s+(?:async\s+)?(?:(?P<symbol>[^\s()]+)(?:\s+\[as [^\]]+\])?\s+\()?(?:file://)?(?P<path>[^\s()]+?\.(?:ts|tsx|mts|cts)):(?P<line>\d+):\d+\)?")


def _text(node: Any) -> str:
    return node.text.decode("utf-8", "replace") if node is not None and node.text is not None else ""


def _walk(root: Any, on_node: Callable[[Any, list[str]], str | None]) -> None:
    """Depth-first walk. on_node returns the name to push onto the container stack for the node's children."""
    stack: list[tuple[Any, list[str]]] = [(root, [])]
    while stack:
        node, containers = stack.pop()
        pushed = on_node(node, containers)
        child_containers = [*containers, pushed] if pushed else containers
        for child in reversed(node.children):
            stack.append((child, child_containers))


class CSharpAnalyzer:
    language = "C#"
    name = "tree-sitter-c-sharp"
    version = version("tree-sitter-c-sharp")
    extensions = (".cs",)

    def __init__(self) -> None:
        self._parser = tree_sitter.Parser(tree_sitter.Language(tree_sitter_c_sharp.language()))

    def symbols(self, path: str, text: str) -> list[Symbol]:
        tree = self._parser.parse(text.encode("utf-8"))
        found: list[Symbol] = []
        file_namespace = ""
        for child in tree.root_node.children:
            if child.type == "file_scoped_namespace_declaration":
                file_namespace = _text(child.child_by_field_name("name"))

        def on_node(node: Any, containers: list[str]) -> str | None:
            if node.type == "namespace_declaration":
                return _text(node.child_by_field_name("name"))
            kind = _CSHARP_KINDS.get(node.type)
            name_node = node.child_by_field_name("name") if kind else None
            if kind is None or name_node is None:
                return None
            name = _text(name_node)
            # A file-scoped namespace applies to every declaration in the file.
            prefix = ".".join(p for p in (file_namespace, *containers) if p)
            member = ".ctor" if kind is Kind.constructor else name
            qualified = f"{prefix}.{member}" if prefix else member
            found.append(Symbol(name=name, qualifiedName=qualified, kind=kind, language=self.language, path=path,
                                startLine=node.start_point[0] + 1, endLine=node.end_point[0] + 1, container=prefix or None))
            return name if node.type in _CSHARP_TYPES else None

        _walk(tree.root_node, on_node)
        return found

    def frames(self, text: str) -> list[StackFrame]:
        result: list[StackFrame] = []
        for m in _CSHARP_FRAME.finditer(text):
            line = int(m.group("line")) if m.group("line") else None
            result.append(frame(self.language, m.group(0), m.group("path"), line, m.group("symbol")))
        return result


class TypeScriptAnalyzer:
    language = "TypeScript"
    name = "tree-sitter-typescript"
    version = version("tree-sitter-typescript")
    extensions = (".ts", ".tsx", ".mts", ".cts")

    def __init__(self) -> None:
        self._ts = tree_sitter.Parser(tree_sitter.Language(tree_sitter_typescript.language_typescript()))
        self._tsx = tree_sitter.Parser(tree_sitter.Language(tree_sitter_typescript.language_tsx()))

    def symbols(self, path: str, text: str) -> list[Symbol]:
        parser = self._tsx if path.endswith(".tsx") else self._ts
        tree = parser.parse(text.encode("utf-8"))
        found: list[Symbol] = []

        def on_node(node: Any, containers: list[str]) -> str | None:
            kind = _TS_KINDS.get(node.type)
            name_node = node.child_by_field_name("name")
            if node.type == "variable_declarator":
                value = node.child_by_field_name("value")
                if value is None or value.type not in _TS_FUNCTION_VALUES or name_node is None or name_node.type != "identifier":
                    return None
                kind = Kind.function
            if kind is None or name_node is None:
                return None
            name = _text(name_node)
            prefix = ".".join(containers)
            kind = Kind.constructor if kind is Kind.method and name == "constructor" else kind
            found.append(Symbol(name=name, qualifiedName=f"{prefix}.{name}" if prefix else name, kind=kind,
                                language=self.language, path=path, startLine=node.start_point[0] + 1,
                                endLine=node.end_point[0] + 1, container=prefix or None))
            return name if node.type in _TS_TYPES else None

        _walk(tree.root_node, on_node)
        return found

    def frames(self, text: str) -> list[StackFrame]:
        return [frame(self.language, m.group(0), m.group("path"), int(m.group("line")), m.group("symbol"))
                for m in _TS_FRAME.finditer(text)]
