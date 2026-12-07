"""
Java detector: Maven pom.xml and Gradle build files. Only what the build file names is reported. A pom.xml that declares
a DTD or entities is not parsed at all (XML entity expansion is a denial-of-service risk), and that is a limitation.
"""

from __future__ import annotations

import re
import xml.etree.ElementTree as ET
from pathlib import PurePosixPath

from hauntops_worker.contracts.generated.discovery_result_schema import DependencyManifest, Module
from hauntops_worker.languages.base import Findings, RepoView, detection, parent_dir

_LANG = "Java"
_GRADLE_FILES = ("build.gradle", "build.gradle.kts")
_SETTINGS_FILES = ("settings.gradle", "settings.gradle.kts")
# (marker in a dependency coordinate, test framework)
_TESTS = (("org.junit.jupiter", "JUnit"), ("junit:junit", "JUnit"), ("org.testng", "TestNG"))
_FRAMEWORKS = (("org.springframework.boot", "Spring Boot"), ("io.quarkus", "Quarkus"), ("io.micronaut", "Micronaut"))
_UNSAFE_XML = re.compile(r"<!DOCTYPE|<!ENTITY", re.IGNORECASE)


def _local(tag: str) -> str:
    return tag.rsplit("}", 1)[-1]


def _pom_coordinates(text: str) -> tuple[str | None, list[str]]:
    root = ET.fromstring(text)  # noqa: S314 - DTDs and entities are refused before parsing
    artifact = next((c.text for c in root if _local(c.tag) == "artifactId"), None)
    coords = []
    for dep in root.iter():
        if _local(dep.tag) != "dependency":
            continue
        fields = {_local(c.tag): (c.text or "").strip() for c in dep}
        coords.append(f"{fields.get('groupId', '')}:{fields.get('artifactId', '')}")
    return artifact, coords


class JavaDetector:
    name = "java"

    def _record(self, found: Findings, path: str, coords: list[str], tool: str, name: str) -> None:
        found.modules.append(Module(name=name, path=parent_dir(path), language=_LANG, buildTool=tool))
        found.build_tools.append(detection(tool, _LANG, path, PurePosixPath(path).name))
        seen: set[str] = set()
        for marker, framework in _TESTS:
            if framework not in seen and any(marker in c for c in coords):
                seen.add(framework)
                found.test_frameworks.append(detection(framework, _LANG, path, f"dependency {marker}"))
        for marker, framework in _FRAMEWORKS:
            if any(c.startswith(marker) for c in coords):
                found.frameworks.append(detection(framework, _LANG, path, f"dependency {marker}"))

    def detect(self, view: RepoView) -> Findings:
        found = Findings()
        for path in view.named("pom.xml"):
            found.manifests.append(DependencyManifest(path=path, kind="pom.xml"))
            text = view.read(path)
            if text is None:
                found.limitations.append(f"{path} could not be read, so its dependencies are unknown.")
                continue
            if _UNSAFE_XML.search(text):
                found.limitations.append(f"{path} declares a DTD or XML entities, so it was not parsed and its dependencies are unknown.")
                continue
            try:
                artifact, coords = _pom_coordinates(text)
            except ET.ParseError:
                found.limitations.append(f"{path} is not well-formed XML, so its dependencies are unknown.")
                continue
            self._record(found, path, coords, "Maven", artifact or PurePosixPath(parent_dir(path) or ".").name or "root")
        for path in view.named(*_SETTINGS_FILES):
            found.manifests.append(DependencyManifest(path=path, kind=PurePosixPath(path).name))
        for path in view.named(*_GRADLE_FILES):
            found.manifests.append(DependencyManifest(path=path, kind=PurePosixPath(path).name))
            text = view.read(path)
            if text is None:
                found.limitations.append(f"{path} could not be read, so its dependencies are unknown.")
                continue
            coords = re.findall(r"""["']([\w.\-]+:[\w.\-]+)(?::[^"']*)?["']""", text)
            if "useJUnitPlatform" in text and not any("org.junit" in c for c in coords):
                coords.append("org.junit.jupiter:implied-by-useJUnitPlatform")
            self._record(found, path, coords, "Gradle", PurePosixPath(parent_dir(path) or ".").name or "root")
        return found
