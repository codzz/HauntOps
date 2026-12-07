"""Go, Java and JavaScript: discovery detectors, which sandbox runner each test framework gets, and code analyzers."""

from __future__ import annotations

import pytest

from hauntops_worker.analyzers import extract_frames
from hauntops_worker.analyzers.index import SymbolIndex
from hauntops_worker.analyzers.treesitter import GoAnalyzer, JavaAnalyzer, JavaScriptAnalyzer
from hauntops_worker.contracts.generated.code_analysis_schema import Kind
from hauntops_worker.contracts.generated.discovery_result_schema import (
    DependencyManifest,
    DetectedByItem,
    Detection,
    DiscoveryResult,
)
from hauntops_worker.languages.base import RepoView
from hauntops_worker.languages.go import GoDetector
from hauntops_worker.languages.java import JavaDetector
from hauntops_worker.languages.runners import plan_runs, runner_for
from hauntops_worker.repos import FileEntry


def view(files: dict[str, str]) -> RepoView:
    return RepoView(files=tuple(FileEntry(path=p, size=len(t)) for p, t in files.items()), read=files.get)


# ---- detectors ------------------------------------------------------------------------------------------------


def test_go_module_with_test_files() -> None:
    found = GoDetector().detect(view({"go.mod": "module example.com/shop\n\ngo 1.22\n", "cart/cart.go": "package cart\n",
                                      "cart/cart_test.go": "package cart\n", "vendor/x/x_test.go": ""}))
    assert [(m.name, m.path, m.language, m.buildTool) for m in found.modules] == [("example.com/shop", "", "Go", "Go modules")]
    [tests] = found.test_frameworks
    assert tests.name == "go test" and tests.language == "Go"
    assert tests.detectedBy[0].path == "go.mod" and tests.detectedBy[0].rule == "1 _test.go file(s)"


def test_go_module_without_tests_has_no_test_framework() -> None:
    found = GoDetector().detect(view({"svc/go.mod": "module example.com/svc\n", "svc/main.go": "package main\n"}))
    assert found.test_frameworks == [] and found.modules[0].path == "svc"


POM = """<?xml version="1.0"?>
<project xmlns="http://maven.apache.org/POM/4.0.0">
  <artifactId>shop</artifactId>
  <dependencies>
    <dependency><groupId>org.springframework.boot</groupId><artifactId>spring-boot-starter-web</artifactId></dependency>
    <dependency><groupId>org.junit.jupiter</groupId><artifactId>junit-jupiter</artifactId><scope>test</scope></dependency>
  </dependencies>
</project>
"""


def test_maven_project_with_junit() -> None:
    found = JavaDetector().detect(view({"pom.xml": POM}))
    assert [(t.name, t.detectedBy[0].path) for t in found.test_frameworks] == [("JUnit", "pom.xml")]
    assert [f.name for f in found.frameworks] == ["Spring Boot"]
    assert found.modules[0].name == "shop" and found.modules[0].buildTool == "Maven"


def test_gradle_kotlin_dsl_project_with_junit_and_testng() -> None:
    gradle = 'dependencies {\n  testImplementation("org.junit.jupiter:junit-jupiter:5.11.4")\n  testImplementation("org.testng:testng:7.10.2")\n}\n'
    found = JavaDetector().detect(view({"settings.gradle.kts": 'include("api")\n', "api/build.gradle.kts": gradle}))
    assert sorted(t.name for t in found.test_frameworks) == ["JUnit", "TestNG"]
    assert found.modules[0].buildTool == "Gradle" and found.modules[0].path == "api"
    assert {m.path for m in found.manifests} == {"settings.gradle.kts", "api/build.gradle.kts"}


@pytest.mark.parametrize("decl", ["<!DOCTYPE project [<!ENTITY x 'y'>]>", "<!ENTITY lol 'lol'>"])
def test_a_pom_with_a_dtd_or_entity_is_not_parsed(decl: str) -> None:
    found = JavaDetector().detect(view({"pom.xml": decl + POM}))
    assert found.test_frameworks == []
    assert any("pom.xml" in lim and "DTD" in lim for lim in found.limitations)


# ---- runner map -----------------------------------------------------------------------------------------------


def detection(name: str, language: str, *paths: str) -> Detection:
    return Detection(name=name, language=language, detectedBy=[DetectedByItem(path=p, rule="test") for p in paths])


def result(*frameworks: Detection, files: tuple[str, ...] = ()) -> DiscoveryResult:
    manifests = [DependencyManifest(path=f, kind=f.rsplit("/", 1)[-1]) for f in files]
    return DiscoveryResult.model_construct(testFrameworks=list(frameworks), dependencyManifests=manifests, buildTools=[], modules=[])


@pytest.mark.parametrize("framework, path, expected", [
    ("Jest", "web/package.json", "jest"), ("Vitest", "package.json", "vitest"), ("Mocha", "package.json", "mocha"),
    ("go test", "go.mod", "go-test"), ("JUnit", "pom.xml", "maven-test"), ("TestNG", "core/build.gradle.kts", "gradle-test"),
    ("Cypress", "package.json", None), ("JUnit", "ivy.xml", None),
])
def test_runner_for_each_framework_and_build_file(framework: str, path: str, expected: str | None) -> None:
    assert runner_for(framework, path) == expected


def test_node_and_go_targets_are_the_project_directory() -> None:
    plans, unsupported = plan_runs(result(detection("Jest", "TypeScript", "web/package.json"),
                                          detection("go test", "Go", "go.mod"), detection("Cypress", "TypeScript", "web/package.json")))
    assert [(p.runner, p.target) for p in plans] == [("jest", "web"), ("go-test", "")]
    assert unsupported == ["Cypress"]


def test_maven_multi_module_runs_once_from_the_top_level_pom() -> None:
    plans, _ = plan_runs(result(detection("JUnit", "Java", "core/pom.xml", "pom.xml", "api/pom.xml")))
    assert [(p.runner, p.target) for p in plans] == [("maven-test", "")]


def test_gradle_runs_from_the_directory_holding_settings_gradle() -> None:
    files = ("settings.gradle.kts", "core/build.gradle.kts", "api/build.gradle.kts")
    plans, _ = plan_runs(result(detection("JUnit", "Java", "core/build.gradle.kts", "api/build.gradle.kts"), files=files))
    assert [(p.runner, p.target) for p in plans] == [("gradle-test", "")]
    lone, _ = plan_runs(result(detection("JUnit", "Java", "tools/build.gradle"), files=("tools/build.gradle",)))
    assert [(p.runner, p.target) for p in lone] == [("gradle-test", "tools")]


# ---- analyzers ------------------------------------------------------------------------------------------------

GO_SOURCE = """package cart

type Cart struct {
	items []int
}

type Store interface {
	Load() error
}

func Add(a, b int) int {
	return a + b
}

func (s *Server) Handle(n int) int {
	return n
}
"""


def test_go_symbols_are_qualified_by_package_and_receiver() -> None:
    symbols = {s.qualifiedName: s.kind for s in GoAnalyzer().symbols("cart/cart.go", GO_SOURCE)}
    assert symbols == {"cart.Cart": Kind.struct, "cart.Store": Kind.interface, "cart.Add": Kind.function,
                       "cart.Server.Handle": Kind.method}


def test_go_panic_frames_carry_path_line_and_a_normalised_symbol() -> None:
    text = ("panic: runtime error\n\ngoroutine 1 [running]:\n"
            "main.(*Server).handle(0xc000010000, {0x0, 0x0})\n\t/app/server.go:42 +0x1d\n"
            "example.com/shop/cart.Add(...)\n\t/app/cart/cart.go:12\n")
    frames = GoAnalyzer().frames(text)
    assert [(f.path, f.line, f.symbol) for f in frames] == [("/app/server.go", 42, "main.Server.handle"),
                                                            ("/app/cart/cart.go", 12, "cart.Add")]


JAVA_SOURCE = """package com.shop;

public class Orders {
    public Orders() {}

    public int total(int n) {
        return n;
    }

    static class Line {
        int total() { return 1; }
    }

    enum Status { OPEN }
}
"""


def test_java_symbols_carry_the_package() -> None:
    symbols = {s.qualifiedName: s.kind for s in JavaAnalyzer().symbols("src/main/java/com/shop/Orders.java", JAVA_SOURCE)}
    assert symbols == {"com.shop.Orders": Kind.class_, "com.shop.Orders.Orders": Kind.constructor,
                       "com.shop.Orders.total": Kind.method, "com.shop.Orders.Line": Kind.class_,
                       "com.shop.Orders.Line.total": Kind.method, "com.shop.Orders.Status": Kind.enum}


def test_java_frames_build_the_path_from_the_package() -> None:
    text = ("java.lang.IllegalStateException: boom\n"
            "\tat com.shop.Orders$Line.total(Orders.java:42)\n"
            "\tat com.shop.Orders.lambda$create$0(Orders.java:7)\n"
            "\tat java.base/jdk.internal.reflect.NativeMethodAccessorImpl.invoke0(Native Method)\n")
    frames = JavaAnalyzer().frames(text)
    assert [(f.path, f.line, f.symbol) for f in frames] == [
        ("com/shop/Orders.java", 42, "com.shop.Orders.Line.total"),
        ("com/shop/Orders.java", 7, "com.shop.Orders.create"),
        (None, None, "jdk.internal.reflect.NativeMethodAccessorImpl.invoke0"),
    ]


def test_a_java_frame_matches_the_file_in_its_package_not_another_with_the_same_name() -> None:
    index = SymbolIndex(commit="x")
    analyzer = JavaAnalyzer()
    index.add("src/main/java/com/shop/Orders.java", analyzer.symbols("src/main/java/com/shop/Orders.java", JAVA_SOURCE))
    other = JAVA_SOURCE.replace("package com.shop;", "package com.legacy;")
    index.add("legacy/src/com/legacy/Orders.java", analyzer.symbols("legacy/src/com/legacy/Orders.java", other))
    [frame] = analyzer.frames("\tat com.shop.Orders.total(Orders.java:7)\n")
    match = index.match(frame)
    assert match.symbol is not None and match.symbol.path == "src/main/java/com/shop/Orders.java"
    assert match.symbol.qualifiedName == "com.shop.Orders.total"


def test_javascript_symbols_and_frames() -> None:
    source = "function createOrder(x) {\n  return x;\n}\nconst total = (a) => a;\nclass Cart { add() {} }\n"
    symbols = {s.qualifiedName for s in JavaScriptAnalyzer().symbols("src/orders.js", source)}
    assert symbols == {"createOrder", "total", "Cart", "Cart.add"}
    frames = extract_frames("TypeError: x\n    at createOrder (/app/src/orders.js:2:13)\n    at /app/src/index.mjs:9:3\n")
    assert [(f.language, f.path, f.line, f.symbol) for f in frames] == [
        ("JavaScript", "/app/src/orders.js", 2, "createOrder"), ("JavaScript", "/app/src/index.mjs", 9, None)]


def test_a_library_java_frame_is_not_pinned_to_a_repository_file_that_only_shares_the_name() -> None:
    index = SymbolIndex(commit="x")
    other = JAVA_SOURCE.replace("package com.shop;", "package com.other;")
    index.add("src/main/java/com/other/Orders.java", JavaAnalyzer().symbols("src/main/java/com/other/Orders.java", other))
    [frame] = JavaAnalyzer().frames("\tat org.lib.Orders.total(Orders.java:7)\n")
    assert index.match(frame).matchedBy.value != "file_and_line"


def test_java_frames_with_a_class_loader_prefix_or_no_line_number() -> None:
    text = "\tat app//com.shop.Orders.total(Orders.java:42)\n\tat com.shop.Orders.add(Orders.java)\n"
    frames = extract_frames(text)
    assert [(f.language, f.path, f.line, f.symbol) for f in frames] == [
        ("Java", "com/shop/Orders.java", 42, "com.shop.Orders.total"),
        ("Java", "com/shop/Orders.java", None, "com.shop.Orders.add"),
    ]
