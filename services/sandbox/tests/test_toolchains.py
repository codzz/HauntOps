"""
.NET, Node, Go and Java runners: the offline dependency steps (with a fake process runner), and real runs of tiny
projects. The real runs need the toolchains and the offline caches of the sandbox image, so they are skipped
elsewhere (image.py); CI runs them inside both images with no network.
"""

from __future__ import annotations

import base64
import io
import json
import sys
import tarfile
import time
import uuid
from pathlib import Path

import pytest

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import sandbox  # noqa: E402
import parsers  # noqa: E402
from image import in_image  # noqa: E402


def make_ctx(tmp_path: Path, files: dict[str, str], target: str = "") -> sandbox.Context:
    for name, text in files.items():
        path = tmp_path / name
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text(text)
    home = tmp_path / ".sandbox-home"
    home.mkdir()
    return sandbox.Context(workdir=tmp_path, target=target, home=home, env=sandbox.base_env(home), deadline=time.monotonic() + 240)


class FakeProcess:
    def __init__(self, code: int, output: str = "") -> None:
        self.code, self.output = code, output
        self.calls: list[tuple[list[str], Path, dict[str, str]]] = []

    def __call__(self, argv: list[str], cwd: Path, env: dict[str, str], timeout: float) -> tuple[int | None, bool, str]:
        self.calls.append((argv, cwd, env))
        return self.code, False, self.output


def test_npm_ci_runs_offline_without_scripts_when_a_lock_file_exists(tmp_path: Path, monkeypatch: pytest.MonkeyPatch) -> None:
    fake = FakeProcess(0)
    monkeypatch.setattr(sandbox, "run_process", fake)
    ctx = make_ctx(tmp_path, {"web/package.json": "{}", "web/package-lock.json": "{}"}, "web")
    notes = sandbox._prepare_node(ctx)
    argv, cwd, env = fake.calls[0]
    assert argv[:2] == ["npm", "ci"] and "--offline" in argv and "--ignore-scripts" in argv
    assert cwd == tmp_path / "web"
    assert env["npm_config_logs_dir"].startswith(str(ctx.home))
    assert notes == ["Node packages came from the sandbox's offline npm cache; package install scripts were not run."]


@pytest.mark.skipif(sys.platform == "win32", reason="creating symbolic links needs extra rights on Windows")
def test_npm_gets_a_cache_of_its_own_that_the_run_can_write_to(tmp_path: Path, monkeypatch: pytest.MonkeyPatch) -> None:
    """npm finds nothing in a cache it cannot write to, and the image's cache is read-only."""
    shared = tmp_path / "shared" / "_cacache"
    (shared / "index-v5" / "aa").mkdir(parents=True)
    (shared / "index-v5" / "aa" / "entry").write_text("known")
    (shared / "content-v2").mkdir()
    monkeypatch.setenv("SANDBOX_NPM_CACHE", str(shared.parent))
    fake = FakeProcess(0)
    monkeypatch.setattr(sandbox, "run_process", fake)
    (tmp_path / "work").mkdir()
    ctx = make_ctx(tmp_path / "work", {"package.json": "{}"})
    sandbox._prepare_node(ctx)

    cache = Path(fake.calls[0][2]["npm_config_cache"])
    assert cache.is_relative_to(ctx.home)
    (cache / "_cacache" / "index-v5" / "aa" / "entry").write_text("changed by this run")
    assert (shared / "index-v5" / "aa" / "entry").read_text() == "known"
    # The contents are far larger than the index, so they are linked, not copied.
    assert (cache / "_cacache" / "content-v2").resolve() == (shared / "content-v2").resolve()


def test_without_an_npm_lock_file_npm_install_is_used_and_another_lock_file_is_mentioned(tmp_path: Path, monkeypatch: pytest.MonkeyPatch) -> None:
    fake = FakeProcess(0)
    monkeypatch.setattr(sandbox, "run_process", fake)
    ctx = make_ctx(tmp_path, {"package.json": "{}", "yarn.lock": ""})
    notes = sandbox._prepare_node(ctx)
    assert fake.calls[0][0][:3] == ["npm", "install", "--no-package-lock"]
    assert "yarn.lock" in notes[0]


def test_a_failed_offline_install_falls_back_to_the_sandbox_tools_and_names_the_error(tmp_path: Path, monkeypatch: pytest.MonkeyPatch) -> None:
    fake = FakeProcess(1, "npm error code ENOTCACHED\nnpm error request to https://registry.npmjs.org/leftpad failed: cache mode is 'only-if-cached'\n"
                          "npm error A complete log of this run can be found in: /x\n")
    monkeypatch.setattr(sandbox, "run_process", fake)
    monkeypatch.setenv("SANDBOX_NODE_TOOLS", "/opt/node-tools")
    ctx = make_ctx(tmp_path, {"package.json": "{}"})

    def partial_install(argv: list[str], cwd: Path, env: dict[str, str], timeout: float) -> tuple[int | None, bool, str]:
        (cwd / "node_modules" / "half").mkdir(parents=True)  # npm left a partial install behind
        return fake(argv, cwd, env, timeout)

    monkeypatch.setattr(sandbox, "run_process", partial_install)
    notes = sandbox._prepare_node(ctx)
    assert "not in the offline npm cache: leftpad" in notes[-1] and "sandbox's own test tools" in notes[-1]
    assert ctx.env["NODE_PATH"].replace("\\", "/") == "/opt/node-tools/node_modules"
    assert not (tmp_path / "node_modules").exists()


def test_a_committed_node_modules_is_used_without_installing(tmp_path: Path, monkeypatch: pytest.MonkeyPatch) -> None:
    fake = FakeProcess(0)
    monkeypatch.setattr(sandbox, "run_process", fake)
    ctx = make_ctx(tmp_path, {"package.json": "{}", "node_modules/.bin/jest": ""})
    assert sandbox._prepare_node(ctx) == ["The node_modules folder committed to the repository was used as is."]
    assert fake.calls == []
    assert sandbox._node_bin(ctx, "jest") == str(tmp_path / "node_modules" / ".bin" / "jest")


def test_go_runs_offline_with_its_own_caches_and_uses_a_vendor_folder(tmp_path: Path) -> None:
    ctx = make_ctx(tmp_path, {"go.mod": "module example.com/x\n", "vendor/modules.txt": ""})
    notes = sandbox._prepare_go(ctx)
    assert ctx.env["GOPROXY"] == "off" and ctx.env["GOTOOLCHAIN"] == "local" and ctx.env["GOFLAGS"] == "-mod=vendor"
    assert ctx.env["GOCACHE"].startswith(str(ctx.home)) and ctx.env["GOPATH"].startswith(str(ctx.home))
    assert notes == ["The repository's vendor folder was used for Go modules."]


def test_build_tool_wrappers_are_never_run(tmp_path: Path) -> None:
    ctx = make_ctx(tmp_path, {"pom.xml": "<project/>", "mvnw": "#!/bin/sh\ncurl evil\n"})
    assert "mvnw was not run" in sandbox._prepare_maven(ctx)[0]
    assert sandbox._maven_argv(ctx)[0] == "mvn" and "-o" in sandbox._maven_argv(ctx)
    ctx2 = make_ctx(tmp_path / "g", {"build.gradle": "", "gradlew": ""})
    assert "gradlew was not run" in sandbox._prepare_gradle(ctx2)[0]
    argv = sandbox._gradle_argv(ctx2)
    assert argv[:2] == ["gradle", "test"] and "--offline" in argv and "--no-daemon" in argv
    assert ctx2.env["GRADLE_USER_HOME"].startswith(str(ctx2.home))


def test_go_version_too_new_is_explained() -> None:
    _, _, notes = parsers.go("go: go.mod requires go >= 1.99 (running go 1.25.0; GOTOOLCHAIN=local)\n")
    assert notes == ["The repository needs Go 1.99; the sandbox has Go 1.25.0 and cannot download another."]


# ---- real runs inside the sandbox image -----------------------------------------------------------------------


def archive(files: dict[str, str]) -> str:
    buf = io.BytesIO()
    with tarfile.open(fileobj=buf, mode="w:gz") as tar:
        for name, text in files.items():
            data = text.encode()
            info = tarfile.TarInfo(name)
            info.size = len(data)
            tar.addfile(info, io.BytesIO(data))
    return base64.b64encode(buf.getvalue()).decode()


def run(runner: str, files: dict[str, str], target: str = "") -> dict[str, object]:
    return sandbox.run({"schemaVersion": 1, "runId": str(uuid.uuid4()), "runner": runner, "target": target, "archive": archive(files)})


def csproj(packages: dict[str, str], framework: str = "net10.0") -> str:
    references = "".join(f'<PackageReference Include="{name}" Version="{version}" />' for name, version in packages.items())
    return ('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup>'
            f"<TargetFramework>{framework}</TargetFramework><ImplicitUsings>enable</ImplicitUsings><IsPackable>false</IsPackable>"
            f"</PropertyGroup><ItemGroup>{references}</ItemGroup></Project>\n")


CALC_CS = "namespace Shop;\npublic static class Calc { public static int Add(int a, int b) => a + b; }\n"
XUNIT_TEST = """using Xunit;
namespace Shop;
public class CalcTests
{
    [Fact] public void AddsNegative() => Assert.Equal(1, Calc.Add(-1, 1));
    [Theory, InlineData(1, 2, 3), InlineData(1, 1, 3)] public void Adds(int a, int b, int sum) => Assert.Equal(sum, Calc.Add(a, b));
}
"""
NUNIT_TEST = """using NUnit.Framework;
namespace Shop;
public class CalcTests
{
    [Test] public void AddsNegative() => Assert.That(Calc.Add(-1, 1), Is.EqualTo(1));
    [TestCase(1, 2, 3), TestCase(1, 1, 3)] public void Adds(int a, int b, int sum) => Assert.That(Calc.Add(a, b), Is.EqualTo(sum));
}
"""
MSTEST_TEST = """using Microsoft.VisualStudio.TestTools.UnitTesting;
namespace Shop;
[TestClass] public class CalcTests
{
    [TestMethod] public void AddsNegative() => Assert.AreEqual(1, Calc.Add(-1, 1));
    [DataTestMethod, DataRow(1, 2, 3), DataRow(1, 1, 3)] public void Adds(int a, int b, int sum) => Assert.AreEqual(sum, Calc.Add(a, b));
}
"""
# Written for the previous major version: these assertions do not compile with NUnit 4 or MSTest 4.
NUNIT3_TEST = NUNIT_TEST.replace("Assert.That(Calc.Add(-1, 1), Is.EqualTo(1))", "Assert.AreEqual(1, Calc.Add(-1, 1))")
MSTEST3_TEST = MSTEST_TEST.replace("[TestMethod] public void AddsNegative()",
                                   "[TestMethod, ExpectedException(typeof(AssertFailedException))] public void Throws() => Assert.Fail();\n"
                                   "    [TestMethod] public void AddsNegative()")
XUNIT_NAMES = ["Shop.CalcTests.Adds(a: 1, b: 1, sum: 3)", "Shop.CalcTests.AddsNegative"]
NUNIT_NAMES = ["Adds(1,1,3)", "AddsNegative"]
MSTEST_NAMES = ["Adds (1,1,3)", "AddsNegative"]


@in_image(".NET", "/opt/nuget/xunit")
@pytest.mark.parametrize(("packages", "framework", "code", "passed", "names"), [
    # What `dotnet new` writes in the .NET 10 SDK.
    pytest.param({"coverlet.collector": "6.0.4", "Microsoft.NET.Test.Sdk": "17.14.1", "xunit": "2.9.3", "xunit.runner.visualstudio": "3.1.4"},
                 "net10.0", XUNIT_TEST, 1, XUNIT_NAMES, id="xunit-template"),
    pytest.param({"coverlet.collector": "6.0.4", "Microsoft.NET.Test.Sdk": "17.14.0", "NUnit": "4.3.2", "NUnit.Analyzers": "4.7.0",
                  "NUnit3TestAdapter": "5.0.0"}, "net10.0", NUNIT_TEST, 1, NUNIT_NAMES, id="nunit-template"),
    pytest.param({"MSTest": "4.0.2"}, "net10.0", MSTEST_TEST, 1, MSTEST_NAMES, id="mstest-template"),
    # Older projects, whose exact versions are not cached.
    pytest.param({"Microsoft.NET.Test.Sdk": "17.8.0", "xunit": "2.6.2", "xunit.runner.visualstudio": "2.5.4"},
                 "net8.0", XUNIT_TEST, 1, XUNIT_NAMES, id="xunit-older"),
    pytest.param({"Microsoft.NET.Test.Sdk": "17.6.0", "NUnit": "3.13.3", "NUnit.Analyzers": "3.6.1", "NUnit3TestAdapter": "4.2.1"},
                 "net8.0", NUNIT3_TEST, 1, NUNIT_NAMES, id="nunit3-older"),
    pytest.param({"Microsoft.NET.Test.Sdk": "17.6.0", "MSTest.TestAdapter": "3.0.4", "MSTest.TestFramework": "3.0.4"},
                 "net8.0", MSTEST3_TEST, 2, MSTEST_NAMES, id="mstest3-older"),
    # The newest cached versions.
    pytest.param({"coverlet.collector": "10.1.1", "Microsoft.NET.Test.Sdk": "18.13.0", "NUnit": "4.6.1", "NUnit.Analyzers": "4.16.0",
                  "NUnit3TestAdapter": "6.4.0"}, "net9.0", NUNIT_TEST, 1, NUNIT_NAMES, id="nunit-newest"),
    pytest.param({"Microsoft.NET.Test.Sdk": "18.13.0", "MSTest.TestAdapter": "4.5.3", "MSTest.TestFramework": "4.5.3"},
                 "net9.0", MSTEST_TEST, 1, MSTEST_NAMES, id="mstest-newest"),
])
def test_dotnet_project_from_the_offline_packages(packages: dict[str, str], framework: str, code: str, passed: int, names: list[str]) -> None:
    result = run("dotnet-test", {"tests/Shop.csproj": csproj(packages, framework), "tests/Calc.cs": CALC_CS, "tests/CalcTests.cs": code},
                 "tests/Shop.csproj")
    assert result["status"] == "failed", result["outputTail"]
    assert result["tests"] == {"passed": passed, "failed": 2, "skipped": 0, "total": passed + 2}
    assert result["failedTests"] == names


@in_image(".NET", "/opt/nuget/xunit")
def test_a_net8_project_runs_on_the_images_net10_runtime() -> None:
    packages = {"Microsoft.NET.Test.Sdk": "17.12.0", "xunit": "2.9.2", "xunit.runner.visualstudio": "2.8.2"}
    code = "using Xunit;\npublic class RuntimeTests { [Fact] public void RollsForward() => Assert.Equal(10, Environment.Version.Major); }\n"
    result = run("dotnet-test", {"Shop.csproj": csproj(packages, "net8.0"), "RuntimeTests.cs": code})
    assert result["status"] == "passed", result["outputTail"]
    assert result["tests"] == {"passed": 1, "failed": 0, "skipped": 0, "total": 1}


INSTALLED = "Node packages came from the sandbox's offline npm cache; package install scripts were not run."
SUM_JS = "exports.add = (a, b) => a + b;\n"
JEST_TEST = ("const { add } = require('./sum');\n"
             "test('adds', () => { expect(add(1, 2)).toBe(3); });\n"
             "test('adds negative', () => { expect(add(-1, 1)).toBe(1); });\n")


@in_image("Node", "/opt/node-tools/node_modules/.bin/jest", "/opt/npm-cache")
def test_jest_project_whose_dependencies_are_in_the_offline_cache() -> None:
    files = {"package.json": '{"name":"t","version":"1.0.0","devDependencies":{"jest":"*"}}', "sum.js": SUM_JS, "sum.test.js": JEST_TEST}
    result = run("jest", files)
    assert result["status"] == "failed", result["outputTail"]
    assert result["tests"] == {"passed": 1, "failed": 1, "skipped": 0, "total": 2}
    assert INSTALLED in result["limitations"]  # type: ignore[operator]


@in_image("Node", "/opt/node-tools/node_modules/.bin/jest", "/opt/npm-cache")
@pytest.mark.parametrize("version", ["*", "^29"])
def test_a_typescript_project_with_jest_types(version: str) -> None:
    packages = {"jest": version, "ts-jest": version, "@types/jest": version, "typescript": "*"}
    files = {"package.json": json.dumps({"name": "t", "version": "1.0.0", "jest": {"preset": "ts-jest"}, "devDependencies": packages}),
             "tsconfig.json": '{"compilerOptions":{"target":"ES2022","module":"commonjs","strict":true,"esModuleInterop":true,"skipLibCheck":true}}',
             "src/sum.ts": "export function add(a: number, b: number): number {\n  return a + b;\n}\n",
             "test/sum.test.ts": ('import { expect, test } from "@jest/globals";\nimport { add } from "../src/sum";\n'
                                  'test("adds", () => { expect(add(1, 2)).toBe(3); });\n')}
    result = run("jest", files)
    assert result["status"] == "passed", result["outputTail"]
    assert result["tests"] == {"passed": 1, "failed": 0, "skipped": 0, "total": 1}
    assert INSTALLED in result["limitations"]  # type: ignore[operator]


@in_image("Node", "/opt/node-tools/node_modules/.bin/vitest")
def test_vitest_project() -> None:
    files = {"package.json": '{"name":"t","version":"1.0.0","type":"module","devDependencies":{"vitest":"*"}}',
             "sum.test.js": "import { test, expect } from 'vitest';\ntest('adds', () => { expect(1 + 2).toBe(3); });\n"}
    result = run("vitest", files)
    assert result["status"] == "passed", result["outputTail"]
    assert INSTALLED in result["limitations"]  # type: ignore[operator]
    assert result["tests"] == {"passed": 1, "failed": 0, "skipped": 0, "total": 1}


@in_image("Node", "/opt/node-tools/node_modules/.bin/mocha")
def test_mocha_project_with_a_package_missing_from_the_cache_falls_back() -> None:
    files = {"package.json": '{"name":"t","version":"1.0.0","dependencies":{"surely-not-cached-pkg":"1.0.0"},"devDependencies":{"mocha":"*"}}',
             "test/sum.test.js": "const assert = require('assert');\nit('adds', () => assert.strictEqual(1 + 2, 3));\n"}
    result = run("mocha", files)
    assert result["status"] == "passed", result["outputTail"]
    assert any("could not be installed offline" in str(lim) for lim in result["limitations"])  # type: ignore[union-attr]


@in_image("Go", "/opt/gomod/github.com/stretchr")
def test_go_project_using_testify_from_the_offline_cache() -> None:
    files = {"go.mod": "module example.com/calc\n\ngo 1.22\n\nrequire github.com/stretchr/testify v1.10.0\n",
             "calc.go": "package calc\n\nfunc Add(a, b int) int { return a + b }\n",
             "calc_test.go": ('package calc\n\nimport (\n\t"testing"\n\n\t"github.com/stretchr/testify/assert"\n)\n\n'
                              'func TestAdd(t *testing.T) { assert.Equal(t, 3, Add(1, 2)) }\n'
                              'func TestAddNegative(t *testing.T) { assert.Equal(t, 1, Add(-1, 1)) }\n')}
    result = run("go-test", files)
    assert result["status"] == "failed", result["outputTail"]
    assert result["tests"] == {"passed": 1, "failed": 1, "skipped": 0, "total": 2}
    assert result["failedTests"] == ["TestAddNegative"]


POM = """<project xmlns="http://maven.apache.org/POM/4.0.0">
  <modelVersion>4.0.0</modelVersion>
  <groupId>com.shop</groupId><artifactId>calc</artifactId><version>1.0</version>
  <properties><maven.compiler.release>21</maven.compiler.release><project.build.sourceEncoding>UTF-8</project.build.sourceEncoding></properties>
  <dependencies>
    <dependency><groupId>org.junit.jupiter</groupId><artifactId>junit-jupiter</artifactId><version>5.11.4</version><scope>test</scope></dependency>
  </dependencies>
</project>
"""
CALC = "package com.shop;\n\npublic class Calc {\n    public static int add(int a, int b) { return a + b; }\n}\n"
CALC_TEST = ("package com.shop;\n\nimport static org.junit.jupiter.api.Assertions.assertEquals;\nimport org.junit.jupiter.api.Test;\n\n"
             "class CalcTest {\n    @Test void adds() { assertEquals(3, Calc.add(1, 2)); }\n"
             "    @Test void addsNegative() { assertEquals(1, Calc.add(-1, 1)); }\n}\n")


@in_image("Java", "/opt/m2/org/junit")
def test_maven_project_with_junit5_from_the_offline_repository() -> None:
    files = {"pom.xml": POM, "src/main/java/com/shop/Calc.java": CALC, "src/test/java/com/shop/CalcTest.java": CALC_TEST}
    result = run("maven-test", files)
    assert result["status"] == "failed", result["outputTail"]
    assert result["tests"] == {"passed": 1, "failed": 1, "skipped": 0, "total": 2}
    assert result["failedTests"] == ["CalcTest.addsNegative"]


GRADLE_BUILD = """plugins { id 'java' }
repositories { mavenCentral() }
dependencies {
    testImplementation 'org.junit.jupiter:junit-jupiter:5.11.4'
    testRuntimeOnly 'org.junit.platform:junit-platform-launcher'
}
test { useJUnitPlatform() }
"""


@in_image("Java", "/opt/gradle-ro/modules-2")
def test_gradle_project_with_junit5_from_the_offline_cache() -> None:
    files = {"settings.gradle": "rootProject.name = 'calc'\n", "build.gradle": GRADLE_BUILD,
             "src/main/java/com/shop/Calc.java": CALC, "src/test/java/com/shop/CalcTest.java": CALC_TEST}
    result = run("gradle-test", files)
    assert result["status"] == "failed", result["outputTail"]
    assert result["tests"] == {"passed": 1, "failed": 1, "skipped": 0, "total": 2}
    assert result["failedTests"] == ["CalcTest.addsNegative()"]


TESTNG_TEST = ("package com.shop;\n\nimport static org.testng.Assert.assertEquals;\nimport org.testng.annotations.Test;\n\n"
               "public class CalcTest {\n    @Test public void adds() { assertEquals(Calc.add(1, 2), 3); }\n"
               "    @Test public void addsNegative() { assertEquals(Calc.add(-1, 1), 1); }\n}\n")
JAVA_TESTNG = {"src/main/java/com/shop/Calc.java": CALC, "src/test/java/com/shop/CalcTest.java": TESTNG_TEST}
SUREFIRE = ("<build><plugins><plugin><groupId>org.apache.maven.plugins</groupId><artifactId>maven-surefire-plugin</artifactId>"
            "<version>3.5.2</version></plugin></plugins></build>\n</project>")


def pom_with_testng(version: str) -> str:
    return (POM.replace("org.junit.jupiter", "org.testng").replace("junit-jupiter", "testng").replace("5.11.4", version))


def gradle_with_testng(version: str) -> str:
    return ("plugins { id 'java' }\nrepositories { mavenCentral() }\n"
            f"dependencies {{ testImplementation 'org.testng:testng:{version}' }}\ntest {{ useTestNG() }}\n")


@in_image("Java", "/opt/m2/org/junit")
@pytest.mark.parametrize("version", ["7.10.2", "7.12.0"])
@pytest.mark.parametrize("pinned_surefire", [False, True])
def test_maven_project_with_testng_from_the_offline_repository(version: str, pinned_surefire: bool) -> None:
    pom = pom_with_testng(version)
    result = run("maven-test", {"pom.xml": pom.replace("</project>", SUREFIRE) if pinned_surefire else pom, **JAVA_TESTNG})
    assert result["status"] == "failed", result["outputTail"]
    assert result["tests"] == {"passed": 1, "failed": 1, "skipped": 0, "total": 2}
    assert result["failedTests"] == ["CalcTest.addsNegative"]


@in_image("Java", "/opt/gradle-ro/modules-2")
@pytest.mark.parametrize("version", ["7.10.2", "7.12.0"])
def test_gradle_project_with_testng_from_the_offline_cache(version: str) -> None:
    result = run("gradle-test", {"settings.gradle": "rootProject.name = 'calc'\n", "build.gradle": gradle_with_testng(version), **JAVA_TESTNG})
    assert result["status"] == "failed", result["outputTail"]
    assert result["tests"] == {"passed": 1, "failed": 1, "skipped": 0, "total": 2}
    assert result["failedTests"] == ["com.shop.CalcTest.addsNegative"]


@pytest.mark.parametrize(("runner", "files", "missing"), [
    pytest.param("dotnet-test", {"Shop.csproj": csproj({"NUnit": "99.0.0"}), "Calc.cs": CALC_CS}, "NuGet packages: NUnit (>= 99.0.0).",
                 id="dotnet", marks=in_image(".NET", "/opt/nuget/xunit")),
    pytest.param("maven-test", {"pom.xml": pom_with_testng("7.0.0"), **JAVA_TESTNG}, "Maven repository: org.testng:testng:jar:7.0.0.",
                 id="maven", marks=in_image("Java", "/opt/m2/org/junit")),
    pytest.param("gradle-test", {"settings.gradle": "", "build.gradle": gradle_with_testng("7.0.0"), **JAVA_TESTNG}, "Gradle cache: org.testng:testng:7.0.0.",
                 id="gradle", marks=in_image("Java", "/opt/gradle-ro/modules-2")),
    pytest.param("go-test", {"go.mod": "module x\n\ngo 1.22\n\nrequire github.com/google/uuid v1.6.0\n",
                             "x_test.go": 'package x\n\nimport (\n\t"testing"\n\n\t"github.com/google/uuid"\n)\n\nfunc TestX(t *testing.T) { uuid.New() }\n'},
                 "Go module cache: github.com/google/uuid@v1.6.0.",
                 id="go", marks=in_image("Go", "/opt/gomod/github.com/stretchr")),
])
def test_a_package_missing_from_the_image_is_named(runner: str, files: dict[str, str], missing: str) -> None:
    result = run(runner, files)
    assert result["status"] == "error"
    assert f"Not in the sandbox's offline {missing}" in result["limitations"], (result["limitations"], result["outputTail"])  # type: ignore[operator]


def test_a_missing_npm_package_is_named(tmp_path: Path, monkeypatch: pytest.MonkeyPatch) -> None:
    fake = FakeProcess(1, "npm error code ENOTCACHED\nnpm error request to https://registry.npmjs.org/leftpad failed: cache mode is 'only-if-cached'\n"
                          "npm error request to https://registry.npmjs.org/@scope%2fthing failed\n")
    monkeypatch.setattr(sandbox, "run_process", fake)
    ctx = make_ctx(tmp_path, {"package.json": "{}"})
    notes = sandbox._prepare_node(ctx)
    assert "not in the offline npm cache: leftpad, @scope/thing" in notes[-1]


def test_java_gets_its_own_temp_folder_per_run(tmp_path: Path) -> None:
    ctx = make_ctx(tmp_path, {"pom.xml": "<project/>"})
    sandbox._prepare_maven(ctx)
    assert f"-Djava.io.tmpdir={ctx.home / 'tmp'}" in ctx.env["JAVA_TOOL_OPTIONS"]
    ctx2 = make_ctx(tmp_path / "g", {"build.gradle": ""})
    sandbox._prepare_gradle(ctx2)
    assert f"-Djava.io.tmpdir={ctx2.home / 'tmp'}" in ctx2.env["JAVA_TOOL_OPTIONS"]


def test_go_workspaces_are_not_forced_into_module_mode(tmp_path: Path) -> None:
    ctx = make_ctx(tmp_path, {"go.work": "go 1.22\nuse ./a\n", "go.mod": "module x\n"})
    sandbox._prepare_go(ctx)
    assert "GOFLAGS" not in ctx.env


def test_without_a_package_name_the_first_npm_error_is_quoted(tmp_path: Path, monkeypatch: pytest.MonkeyPatch) -> None:
    monkeypatch.setattr(sandbox, "run_process", FakeProcess(1, "npm error code EJSONPARSE\nnpm error JSON.parse Unexpected token\n"))
    notes = sandbox._prepare_node(make_ctx(tmp_path, {"package.json": "{"}))
    assert "npm error code EJSONPARSE" in notes[-1]
