"""
Code analyzer interface. An analyzer parses source text into symbols and recognises its language's stack frames.
Analyzers only parse; they never import, compile or run repository code.
"""

from __future__ import annotations

from typing import Protocol

from hauntops_worker.contracts.generated.code_analysis_schema import StackFrame, Symbol

MAX_RAW_FRAME = 1000


class Analyzer(Protocol):
    language: str
    name: str
    version: str

    @property
    def extensions(self) -> tuple[str, ...]:
        """File name endings, read-only so a class can declare a fixed set."""
        ...

    def symbols(self, path: str, text: str) -> list[Symbol]:
        """Declarations in one file. Raises on input the parser cannot handle; the caller records a limitation."""
        ...

    def frames(self, text: str) -> list[StackFrame]:
        """Stack frames written in this language's format, in the order they appear."""
        ...


def frame(language: str, raw: str, path: str | None, line: int | None, symbol: str | None) -> StackFrame:
    return StackFrame(language=language, raw=raw.strip()[:MAX_RAW_FRAME], path=path, line=line if line and line > 0 else None,
                      symbol=symbol)
