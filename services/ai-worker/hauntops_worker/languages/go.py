"""Go detector: go.mod files, and _test.go files inside each module."""

from __future__ import annotations

import re
from pathlib import PurePosixPath

from hauntops_worker.contracts.generated.discovery_result_schema import DependencyManifest, Module
from hauntops_worker.languages.base import Findings, RepoView, detection, is_ignored, parent_dir

_LANG = "Go"
_MODULE = re.compile(r"^\s*module\s+(\S+)", re.MULTILINE)
_REQUIRE_TESTIFY = "github.com/stretchr/testify"


def _inside(path: str, directory: str) -> bool:
    return directory == "" or path.startswith(directory + "/")


class GoDetector:
    name = "go"

    def detect(self, view: RepoView) -> Findings:
        found = Findings()
        modules = sorted(view.named("go.mod"), key=lambda p: -len(p))  # innermost module first
        test_files = [f.path for f in view.files if f.path.endswith("_test.go") and not is_ignored(f.path)]
        claimed: set[str] = set()
        for path in sorted(view.named("go.mod")):
            found.manifests.append(DependencyManifest(path=path, kind="go.mod"))
        for path in view.named("go.sum"):
            found.manifests.append(DependencyManifest(path=path, kind="go.sum"))
        results: list[tuple[str, Findings]] = []
        for path in modules:
            directory = parent_dir(path)
            text = view.read(path) or ""
            match = _MODULE.search(text)
            name = match.group(1) if match else (PurePosixPath(directory).name or "root")
            mod = Findings()
            mod.modules.append(Module(name=name, path=directory, language=_LANG, buildTool="Go modules"))
            mod.build_tools.append(detection("Go modules", _LANG, path, "go.mod"))
            mine = [t for t in test_files if _inside(t, directory) and t not in claimed]
            claimed.update(mine)
            if mine:
                mod.test_frameworks.append(detection("go test", _LANG, path, f"{len(mine)} _test.go file(s)"))
            if _REQUIRE_TESTIFY in text:
                mod.frameworks.append(detection("testify", _LANG, path, f"require {_REQUIRE_TESTIFY}"))
            results.append((path, mod))
        for _, mod in sorted(results, key=lambda r: r[0]):
            found.modules += mod.modules
            found.build_tools += mod.build_tools
            found.test_frameworks += mod.test_frameworks
            found.frameworks += mod.frameworks
        return found
