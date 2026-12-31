""".NET detector: MSBuild project and solution files."""

from __future__ import annotations

# Project files are size-capped by the reader, and Python 3.12's expat refuses entity-expansion attacks.
import xml.etree.ElementTree as ET
from pathlib import PurePosixPath

from hauntops_worker.contracts.generated.discovery_result_schema import DependencyManifest, Module
from hauntops_worker.languages.base import Findings, RepoView, detection, parent_dir

_PROJECT_SUFFIXES = {".csproj": "C#", ".fsproj": "F#", ".vbproj": "Visual Basic"}

_SDK_FRAMEWORKS = {
    "microsoft.net.sdk.web": "ASP.NET Core",
    "microsoft.net.sdk.worker": ".NET Worker Service",
    "microsoft.net.sdk.blazorwebassembly": "Blazor WebAssembly",
    "microsoft.net.sdk.razor": "Razor",
}
_PACKAGE_FRAMEWORKS = {
    "microsoft.entityframeworkcore": "Entity Framework Core",
    "microsoft.aspnetcore.signalr": "SignalR",
    "grpc.aspnetcore": "gRPC",
    "masstransit": "MassTransit",
    "dapper": "Dapper",
}
_PACKAGE_TESTS = {
    "xunit": "xUnit", "xunit.v3": "xUnit", "nunit": "NUnit", "mstest.testframework": "MSTest", "mstest": "MSTest",
}


def _strip_ns(tag: str) -> str:
    return tag.rsplit("}", 1)[-1]


class DotnetDetector:
    name = "dotnet"

    def detect(self, view: RepoView) -> Findings:
        found = Findings()
        for sln in view.with_suffix(".sln", ".slnx"):
            found.manifests.append(DependencyManifest(path=sln, kind="solution"))
        for path in view.named("Directory.Packages.props", "Directory.Build.props", "global.json", "packages.config", "packages.lock.json"):
            found.manifests.append(DependencyManifest(path=path, kind=PurePosixPath(path).name))

        projects = view.with_suffix(*_PROJECT_SUFFIXES)
        if projects:
            found.build_tools.append(detection("dotnet", None, projects[0], "MSBuild project file"))
        for path in projects:
            language = _PROJECT_SUFFIXES[PurePosixPath(path).suffix.lower()]
            found.manifests.append(DependencyManifest(path=path, kind="msbuild-project"))
            found.modules.append(Module(name=PurePosixPath(path).stem, path=parent_dir(path), language=language, buildTool="dotnet"))
            text = view.read(path)
            if text is None:
                found.limitations.append(f"{path} could not be read (too large or not UTF-8), so its frameworks are unknown.")
                continue
            try:
                root = ET.fromstring(text)  # noqa: S314 - size-capped, and expat refuses entity expansion (see above)
            except ET.ParseError:
                found.limitations.append(f"{path} is not valid XML, so its frameworks are unknown.")
                continue
            self._read_project(root, path, language, view, found)
        return found

    def _read_project(self, root: ET.Element, path: str, language: str, view: RepoView, found: Findings) -> None:
        sdk = (root.get("Sdk") or "").strip().lower()
        if sdk in _SDK_FRAMEWORKS:
            found.frameworks.append(detection(_SDK_FRAMEWORKS[sdk], language, path, f'Project Sdk="{root.get("Sdk")}"'))

        output_type = ""
        packages: list[str] = []
        for el in root.iter():
            tag = _strip_ns(el.tag)
            if tag == "OutputType" and el.text:
                output_type = el.text.strip().lower()
            elif tag == "PackageReference":
                include = el.get("Include") or el.get("Update")
                if include:
                    packages.append(include.strip())

        for package in packages:
            key = package.lower()
            framework = _PACKAGE_FRAMEWORKS.get(key) or next(
                (v for k, v in _PACKAGE_FRAMEWORKS.items() if key.startswith(k + ".")), None)
            if framework:
                found.frameworks.append(detection(framework, language, path, f"PackageReference {package}"))
            if key in _PACKAGE_TESTS:
                found.test_frameworks.append(detection(_PACKAGE_TESTS[key], language, path, f"PackageReference {package}"))

        is_test = any(p.lower() == "microsoft.net.test.sdk" for p in packages)
        runnable = sdk in _SDK_FRAMEWORKS or output_type in ("exe", "winexe")
        if runnable and not is_test:
            directory = parent_dir(path)
            program = f"{directory}/Program.cs" if directory else "Program.cs"
            if any(f.path == program for f in view.files):
                found.entry_points.append(detection(program, language, path, "runnable project with Program.cs"))
            else:
                found.entry_points.append(detection(PurePosixPath(path).stem, language, path,
                                                    f"runnable project ({'web SDK' if sdk else 'OutputType ' + output_type})"))

