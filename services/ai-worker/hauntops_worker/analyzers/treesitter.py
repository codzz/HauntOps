"""C#, TypeScript, JavaScript, Go and Java analyzers built on Tree-sitter grammars (parsing only, nothing is compiled or run)."""

from __future__ import annotations

import re
from collections.abc import Callable
from importlib.metadata import version
from typing import Any

import tree_sitter
import tree_sitter_c_sharp
import tree_sitter_go
import tree_sitter_java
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
    r"\bat\s+(?P<symbol>[A-Za-z_][\w.`<>\[\],]*?)\((?P<args>[^()\n]*)\)(?:\s+in\s+(?P<path>[^\n]+?\.cs):line\s+(?P<line>\d{1,9})(?!\d))?")
# at createOrder (/app/src/orders.ts:42:13)   or   at /app/src/orders.ts:42:13
_TS_FRAME = re.compile(
    r"\bat\s+(?:async\s+)?(?:(?P<symbol>[^\s()]+)(?:\s+\[as [^\]]+\])?\s+\()?(?:file://)?(?P<path>[^\s()]+?\.(?:ts|tsx|mts|cts)):(?P<line>\d{1,9})(?!\d):\d+\)?")

_JS_FRAME = re.compile(
    r"\bat\s+(?:async\s+)?(?:(?P<symbol>[^\s()]+)(?:\s+\[as [^\]]+\])?\s+\()?(?:file://)?(?P<path>[^\s()]+?\.(?:js|jsx|mjs|cjs)):(?P<line>\d{1,9})(?!\d):\d+\)?")
# Arguments of a JVM frame ("Orders.java:42", "Native Method"): the C# pattern would otherwise read those as C# frames.
_JVM_FRAME_ARGS = re.compile(r"^(?:[\w$\-]+\.(?:java|kt|kts|scala|groovy|clj)(?::\d+)?|Native Method|Unknown Source)$")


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
            if _JVM_FRAME_ARGS.match(m.group("args").strip()):
                continue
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

    def _parser_for(self, path: str) -> Any:
        return self._tsx if path.endswith(".tsx") else self._ts

    def symbols(self, path: str, text: str) -> list[Symbol]:
        tree = self._parser_for(path).parse(text.encode("utf-8"))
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


class JavaScriptAnalyzer(TypeScriptAnalyzer):
    """Plain JavaScript, parsed with the TSX grammar (a superset of JavaScript and JSX)."""

    language = "JavaScript"
    extensions = (".js", ".jsx", ".mjs", ".cjs")

    def _parser_for(self, path: str) -> Any:
        return self._tsx

    def frames(self, text: str) -> list[StackFrame]:
        return [frame(self.language, m.group(0), m.group("path"), int(m.group("line")), m.group("symbol"))
                for m in _JS_FRAME.finditer(text)]


# ---- Go -------------------------------------------------------------------------------------------------------

# main.(*Server).handle(0xc000010000, {0x0, 0x0})
#         /app/server.go:42 +0x1d
_GO_FRAME = re.compile(r"^(?P<func>\S+?)\((?P<args>[^()\n]*)\)[ \t]*\r?\n[ \t]+(?P<path>[^\s:]+\.go):(?P<line>\d{1,9})(?!\d)", re.MULTILINE)


def _go_symbol(func: str) -> str:
    last = func.rsplit("/", 1)[-1]  # drop the module path: example.com/shop/cart.Add -> cart.Add
    last = re.sub(r"\[[^\]]*\]", "", last)  # type parameters
    return re.sub(r"\(\*?([^)]*)\)", r"\1", last)  # receiver: (*Server) -> Server


def _go_receiver(node: Any) -> str | None:
    receiver = node.child_by_field_name("receiver")
    if receiver is None:
        return None
    for param in receiver.children:
        if param.type == "parameter_declaration":
            type_node = param.child_by_field_name("type")
            while type_node is not None and type_node.type in ("pointer_type", "generic_type"):
                type_node = next((c for c in type_node.children if c.type in ("type_identifier", "generic_type", "pointer_type")), None)
            return _text(type_node) if type_node is not None else None
    return None


class GoAnalyzer:
    language = "Go"
    name = "tree-sitter-go"
    version = version("tree-sitter-go")
    extensions = (".go",)

    def __init__(self) -> None:
        self._parser = tree_sitter.Parser(tree_sitter.Language(tree_sitter_go.language()))

    def symbols(self, path: str, text: str) -> list[Symbol]:
        root = self._parser.parse(text.encode("utf-8")).root_node
        package = next((_text(c.children[-1]) for c in root.children if c.type == "package_clause" and c.children), "")
        found: list[Symbol] = []

        def add(name: str, kind: Kind, node: Any, container: str) -> None:
            qualified = ".".join(p for p in (container, name) if p)
            found.append(Symbol(name=name, qualifiedName=qualified, kind=kind, language=self.language, path=path,
                                startLine=node.start_point[0] + 1, endLine=node.end_point[0] + 1, container=container or None))

        for node in root.children:
            name_node = node.child_by_field_name("name")
            if node.type == "function_declaration" and name_node is not None:
                add(_text(name_node), Kind.function, node, package)
            elif node.type == "method_declaration" and name_node is not None:
                receiver = _go_receiver(node)
                add(_text(name_node), Kind.method, node, ".".join(p for p in (package, receiver) if p))
            elif node.type == "type_declaration":
                for spec in node.children:
                    spec_name = spec.child_by_field_name("name")
                    if spec.type != "type_spec" or spec_name is None:
                        continue
                    shape = spec.child_by_field_name("type")
                    kind = {"struct_type": Kind.struct, "interface_type": Kind.interface}.get(shape.type if shape else "", Kind.type)
                    add(_text(spec_name), kind, spec, package)
        return found

    def frames(self, text: str) -> list[StackFrame]:
        return [frame(self.language, m.group(0), m.group("path"), int(m.group("line")), _go_symbol(m.group("func")))
                for m in _GO_FRAME.finditer(text) if not m.group("func").startswith("created")]


# ---- Java -----------------------------------------------------------------------------------------------------

_JAVA_KINDS = {
    "class_declaration": Kind.class_, "interface_declaration": Kind.interface, "enum_declaration": Kind.enum,
    "record_declaration": Kind.record, "annotation_type_declaration": Kind.interface,
    "method_declaration": Kind.method, "constructor_declaration": Kind.constructor,
}
_JAVA_TYPES = {"class_declaration", "interface_declaration", "enum_declaration", "record_declaration", "annotation_type_declaration"}
# at com.shop.Orders$Line.total(Orders.java:42)   at java.base/jdk.internal.Foo.bar(Native Method)
# Module and class-loader prefixes ("java.base/", "app//") come before the class name.
_JAVA_FRAME = re.compile(r"\bat\s+(?:[\w.\-@]*/)*(?P<symbol>[A-Za-z_$][\w$]*(?:\.[\w$<>]+)+)\((?P<source>[^()\n]*)\)")
_JAVA_SOURCE = re.compile(r"^(?P<file>[\w$\-]+\.java)(?::(?P<line>\d{1,9})(?!\d))?$")


def _java_symbol(raw: str) -> tuple[str, list[str]]:
    """Normalised symbol and the package parts: com.shop.Orders$Line.lambda$total$0 -> com.shop.Orders.Line.total."""
    owner, method = raw.rsplit(".", 1)
    parts = owner.split(".")
    package = [p for p in parts[:-1]]
    classes = [c for c in parts[-1].split("$") if c and not c.isdigit()]
    if method.startswith("lambda$"):
        method = method.split("$")[1] if method.count("$") >= 2 else method
    if method == "<init>":
        method = classes[-1] if classes else method
    if method == "<clinit>":
        return ".".join([*package, *classes]), package
    return ".".join([*package, *classes, method]), package


class JavaAnalyzer:
    language = "Java"
    name = "tree-sitter-java"
    version = version("tree-sitter-java")
    extensions = (".java",)

    def __init__(self) -> None:
        self._parser = tree_sitter.Parser(tree_sitter.Language(tree_sitter_java.language()))

    def symbols(self, path: str, text: str) -> list[Symbol]:
        root = self._parser.parse(text.encode("utf-8")).root_node
        package = ""
        for c in root.children:
            if c.type == "package_declaration":
                package = next((_text(n) for n in c.children if n.type in ("scoped_identifier", "identifier")), "")
        found: list[Symbol] = []

        def on_node(node: Any, containers: list[str]) -> str | None:
            kind = _JAVA_KINDS.get(node.type)
            name_node = node.child_by_field_name("name")
            if kind is None or name_node is None:
                return None
            name = _text(name_node)
            prefix = ".".join(p for p in (package, *containers) if p)
            found.append(Symbol(name=name, qualifiedName=f"{prefix}.{name}" if prefix else name, kind=kind,
                                language=self.language, path=path, startLine=node.start_point[0] + 1,
                                endLine=node.end_point[0] + 1, container=prefix or None))
            return name if node.type in _JAVA_TYPES else None

        _walk(root, on_node)
        return found

    def frames(self, text: str) -> list[StackFrame]:
        result: list[StackFrame] = []
        for m in _JAVA_FRAME.finditer(text):
            source = _JAVA_SOURCE.match(m.group("source").strip())
            if source is None and m.group("source").strip() not in ("Native Method", "Unknown Source"):
                continue  # not a Java frame (another language's "at Name(args)")
            symbol, package = _java_symbol(m.group("symbol"))
            path = "/".join([*package, source.group("file")]) if source else None
            line = int(source.group("line")) if source and source.group("line") else None
            result.append(frame(self.language, m.group(0), path, line, symbol))
        return result
