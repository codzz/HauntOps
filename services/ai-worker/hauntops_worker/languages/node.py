"""Node.js detector: package.json files and lock files."""

from __future__ import annotations

import json
from pathlib import PurePosixPath
from typing import Any

from hauntops_worker.contracts.generated.discovery_result_schema import DependencyManifest, Module
from hauntops_worker.languages.base import Findings, RepoView, detection, parent_dir

_FRAMEWORKS = {
    "next": "Next.js", "react": "React", "vue": "Vue", "svelte": "Svelte", "@angular/core": "Angular",
    "express": "Express", "fastify": "Fastify", "koa": "Koa", "@nestjs/core": "NestJS", "hono": "Hono",
}
_TESTS = {
    "jest": "Jest", "vitest": "Vitest", "mocha": "Mocha", "@playwright/test": "Playwright", "cypress": "Cypress", "ava": "AVA",
}
_LOCKS = {"package-lock.json": "npm", "yarn.lock": "Yarn", "pnpm-lock.yaml": "pnpm", "bun.lockb": "Bun", "bun.lock": "Bun"}


class NodeDetector:
    name = "node"

    def detect(self, view: RepoView) -> Findings:
        found = Findings()
        locks = {parent_dir(p): (p, _LOCKS[PurePosixPath(p).name]) for p in view.named(*_LOCKS)}
        for path, _ in locks.values():
            found.manifests.append(DependencyManifest(path=path, kind=PurePosixPath(path).name))

        for path in view.named("package.json"):
            found.manifests.append(DependencyManifest(path=path, kind="package.json"))
            text = view.read(path)
            try:
                data: dict[str, Any] = json.loads(text) if text is not None else {}
            except json.JSONDecodeError:
                data = {}
            if not isinstance(data, dict) or text is None:
                found.limitations.append(f"{path} could not be read as JSON, so its dependencies are unknown.")
                continue

            directory = parent_dir(path)
            deps: dict[str, Any] = {}
            for key in ("devDependencies", "dependencies"):
                if isinstance(data.get(key), dict):
                    deps.update(data[key])
            has_ts = "typescript" in deps or any(f.path == (f"{directory}/tsconfig.json" if directory else "tsconfig.json") for f in view.files)
            language = "TypeScript" if has_ts else "JavaScript"

            lock = locks.get(directory) or locks.get("")
            tool = lock[1] if lock else "npm"
            found.build_tools.append(detection(tool, language, lock[0] if lock else path, "lock file" if lock else "package.json without a lock file"))
            found.modules.append(Module(name=str(data.get("name") or PurePosixPath(directory or ".").name or "root"),
                                        path=directory, language=language, buildTool=tool))

            for dep in deps:
                if dep in _FRAMEWORKS:
                    found.frameworks.append(detection(_FRAMEWORKS[dep], language, path, f"dependency {dep}"))
                if dep in _TESTS:
                    found.test_frameworks.append(detection(_TESTS[dep], language, path, f"dependency {dep}"))

            if isinstance(data.get("main"), str):
                found.entry_points.append(detection(data["main"], language, path, '"main" field'))
            bins = data.get("bin")
            for target in ([bins] if isinstance(bins, str) else list((bins or {}).values()) if isinstance(bins, dict) else []):
                found.entry_points.append(detection(str(target), language, path, '"bin" field'))
            raw_scripts = data.get("scripts")
            scripts = raw_scripts if isinstance(raw_scripts, dict) else {}
            if "start" in scripts:
                found.entry_points.append(detection(f"npm start: {str(scripts['start'])[:200]}", language, path, '"scripts.start"'))
        return found
