"""
Code analyzers. Language-specific parsing lives in this package's language modules; the core uses only ANALYZERS,
extract_frames and build_index. To support a new language, add an Analyzer and register it here.
"""

from __future__ import annotations

from hauntops_worker.analyzers.base import Analyzer
from hauntops_worker.analyzers.index import SymbolIndex, build_index
from hauntops_worker.analyzers.python_ast import PythonAnalyzer
from hauntops_worker.analyzers.treesitter import (
    CSharpAnalyzer,
    GoAnalyzer,
    JavaAnalyzer,
    JavaScriptAnalyzer,
    TypeScriptAnalyzer,
)
from hauntops_worker.contracts.generated.code_analysis_schema import StackFrame

ANALYZERS: list[Analyzer] = [CSharpAnalyzer(), PythonAnalyzer(), TypeScriptAnalyzer(), JavaScriptAnalyzer(), GoAnalyzer(),
                             JavaAnalyzer()]


def analyzers_for(languages: list[str]) -> list[Analyzer]:
    return [a for a in ANALYZERS if a.language in languages]


def extract_frames(text: str, max_frames: int = 50) -> list[StackFrame]:
    """Stack frames of every supported language in `text`, de-duplicated, in order of appearance."""
    found: list[tuple[int, StackFrame]] = []
    for analyzer in ANALYZERS:
        for f in analyzer.frames(text):
            found.append((text.find(f.raw), f))
    seen: set[tuple[str, str | None, int | None, str | None]] = set()
    result: list[StackFrame] = []
    for _, f in sorted(found, key=lambda pair: pair[0]):
        key = (f.language, f.path, f.line, f.symbol)
        if key not in seen:
            seen.add(key)
            result.append(f)
        if len(result) >= max_frames:
            break
    return result


__all__ = ["ANALYZERS", "Analyzer", "SymbolIndex", "analyzers_for", "build_index", "extract_frames"]
