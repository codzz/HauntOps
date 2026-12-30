"""Python analyzer using the standard library ast module (parsing only, nothing is executed)."""

from __future__ import annotations

import ast
import platform
import re

from hauntops_worker.analyzers.base import frame
from hauntops_worker.contracts.generated.code_analysis_schema import Kind, StackFrame, Symbol

# File "/app/pkg/module.py", line 22, in reserve
_FRAME = re.compile(r'File "(?P<path>[^"\n]+\.py)", line (?P<line>\d{1,9})(?!\d), in (?P<symbol>[\w<>.]+)')


def _module_name(path: str) -> str:
    parts = path.removesuffix(".py").split("/")
    if parts[-1] == "__init__":
        parts = parts[:-1]
    return ".".join(p for p in parts if p)


class PythonAnalyzer:
    language = "Python"
    name = "python-ast"
    version = platform.python_version()
    extensions = (".py",)

    def symbols(self, path: str, text: str) -> list[Symbol]:
        tree = ast.parse(text, filename=path)
        module = _module_name(path)
        found: list[Symbol] = []

        def visit(node: ast.AST, container: str | None, in_class: bool) -> None:
            for child in ast.iter_child_nodes(node):
                if isinstance(child, ast.ClassDef):
                    kind, nested_in_class = Kind.class_, True
                elif isinstance(child, (ast.FunctionDef, ast.AsyncFunctionDef)):
                    kind, nested_in_class = (Kind.method if in_class else Kind.function), False
                else:
                    visit(child, container, in_class)
                    continue
                qualified = f"{container}.{child.name}" if container else (f"{module}.{child.name}" if module else child.name)
                found.append(Symbol(name=child.name, qualifiedName=qualified, kind=kind, language=self.language, path=path,
                                    startLine=child.lineno, endLine=child.end_lineno or child.lineno,
                                    container=container or module or None))
                visit(child, qualified, nested_in_class)

        visit(tree, None, False)
        return found

    def frames(self, text: str) -> list[StackFrame]:
        return [frame(self.language, m.group(0), m.group("path"), int(m.group("line")), m.group("symbol"))
                for m in _FRAME.finditer(text)]
