"""Source-language counts by file extension. Markup, data and documentation files are not counted."""

from __future__ import annotations

from collections import Counter
from pathlib import PurePosixPath

from hauntops_worker.contracts.generated.discovery_result_schema import Language
from hauntops_worker.languages.base import is_ignored
from hauntops_worker.repos import FileEntry

EXTENSIONS: dict[str, str] = {
    ".cs": "C#", ".fs": "F#", ".vb": "Visual Basic",
    ".py": "Python",
    ".ts": "TypeScript", ".tsx": "TypeScript", ".mts": "TypeScript", ".cts": "TypeScript",
    ".js": "JavaScript", ".jsx": "JavaScript", ".mjs": "JavaScript", ".cjs": "JavaScript",
    ".java": "Java", ".kt": "Kotlin", ".kts": "Kotlin", ".scala": "Scala", ".groovy": "Groovy",
    ".go": "Go", ".rs": "Rust", ".rb": "Ruby", ".php": "PHP", ".swift": "Swift",
    ".c": "C", ".h": "C", ".cpp": "C++", ".cc": "C++", ".hpp": "C++", ".m": "Objective-C",
    ".ex": "Elixir", ".exs": "Elixir", ".erl": "Erlang", ".hs": "Haskell", ".clj": "Clojure",
    ".dart": "Dart", ".lua": "Lua", ".r": "R", ".jl": "Julia", ".sh": "Shell", ".ps1": "PowerShell", ".sql": "SQL",
}


def count_languages(files: tuple[FileEntry, ...]) -> list[Language]:
    counts: Counter[str] = Counter()
    for f in files:
        if is_ignored(f.path) or f.path.endswith(".d.ts"):
            continue
        language = EXTENSIONS.get(PurePosixPath(f.path).suffix.lower())
        if language:
            counts[language] += 1
    total = sum(counts.values())
    return [
        Language(name=name, files=n, percent=round(100 * n / total, 1))
        for name, n in sorted(counts.items(), key=lambda kv: (-kv[1], kv[0]))
    ]
