"""Result parsers for every runner: counts, failed test names, and no counts when no summary was printed."""

from __future__ import annotations

import sys
from pathlib import Path

import pytest

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import parsers  # noqa: E402

DOTNET_MISSING = """\
  Determining projects to restore...
/work/run-1/Shop.csproj : error NU1100: Unable to resolve 'NUnit (>= 99.0.0)' for 'net10.0'.
/work/run-1/Shop.csproj : error NU1101: Unable to find package Shop.Internal. No packages exist with this id in source(s): local
/work/run-1/Shop.csproj : error NU1102: Unable to find package Shop.Core with version (>= 2.0.0)
/work/run-1/Shop.csproj : error NU1100: Unable to resolve 'NUnit (>= 99.0.0)' for 'net10.0'.
"""

DOTNET_SUBSTITUTED = """\
/work/My Shop/My Shop.csproj : warning NU1603: My Shop depends on NUnit (>= 4.3.2) but NUnit 4.3.2 was not found. NUnit 4.6.1 was resolved instead.
/work/My Shop/My Shop.csproj : warning NU1603: My Shop depends on NUnit (>= 4.3.2) but NUnit 4.3.2 was not found. NUnit 4.6.1 was resolved instead.
  Passed Adds(1,2,3) [< 1 ms]
  Failed Adds(1,1,3) [45 ms]
  Failed Says("a b [c]") [1 s]
  Failed Adds (1,1,3) [< 1 ms]
Test Run Failed.
Total tests: 4
     Passed: 1
     Failed: 3
"""

JEST = """\
 FAIL  src/sum.test.js
  math
    ✓ adds (2 ms)
    ✕ adds negative (3 ms)
    ○ skipped later

  ● math › adds negative

    expect(received).toBe(expected) // Object.is equality

Test Suites: 1 failed, 1 total
Tests:       1 failed, 1 skipped, 2 passed, 4 total
Snapshots:   0 total
Time:        0.512 s
"""

JEST_SUITE_BROKEN = """\
 FAIL  src/sum.test.js
  ● Test suite failed to run

    Cannot find module 'lodash' from 'src/sum.test.js'

Test Suites: 1 failed, 1 total
Tests:       0 total
"""

VITEST = """\
 ❯ src/sum.test.ts (4 tests | 1 failed | 1 skipped) 5ms
   ✓ math > adds 1ms
   × math > adds negative 3ms
     → expected 0 to be 1

⎯⎯⎯⎯⎯⎯⎯ Failed Tests 1 ⎯⎯⎯⎯⎯⎯⎯

 FAIL  src/sum.test.ts > math > adds negative
AssertionError: expected 0 to be 1

 Test Files  1 failed (1)
      Tests  1 failed | 2 passed | 1 skipped (4)
   Start at  10:00:00
"""

MOCHA = """\
  math
    ✔ adds
    1) adds negative
    - later

  1 passing (5ms)
  1 pending
  1 failing

  1) math
       adds negative:

      AssertionError [ERR_ASSERTION]: Expected values to be strictly equal:
      at Context.<anonymous> (test/sum.test.js:9:12)
"""

GO = """\
=== RUN   TestAdd
--- PASS: TestAdd (0.00s)
=== RUN   TestSub
    calc_test.go:12: got 1 want 0
--- FAIL: TestSub (0.00s)
=== RUN   TestTable
=== RUN   TestTable/empty
    --- SKIP: TestTable/empty (0.00s)
FAIL
FAIL\texample.com/calc\t0.002s
ok  \texample.com/other\t0.001s
"""

GO_MISSING = """\
go: downloading github.com/google/uuid v1.6.0
# example.com/calc
calc_test.go:6:2: mkdir /opt/gomod/cache/download/github.com/google/uuid: read-only file system
calc_test.go:7:2: cannot find module providing package golang.org/x/sync/errgroup: module lookup disabled by GOPROXY=off
a/x_test.go:2:8: github.com/google/go-cmp@v0.5.0: module lookup disabled by GOPROXY=off
FAIL\texample.com/calc [setup failed]
"""

GO_BUILD_FAILED = """\
# example.com/broken [example.com/broken.test]
./x.go:3:1: syntax error: non-declaration statement outside function body
FAIL\texample.com/broken [build failed]
FAIL
"""

MAVEN = """\
[INFO] Running com.shop.CalcTest
[ERROR] Tests run: 3, Failures: 1, Errors: 1, Skipped: 0, Time elapsed: 0.03 s <<< FAILURE! -- in com.shop.CalcTest
[INFO] Results:
[INFO]
[ERROR] Failures:
[ERROR]   CalcTest.addsNegative:14 expected: <0> but was: <1>
[ERROR] Errors:
[ERROR]   CalcTest.divides:20 » Arithmetic / by zero
[INFO]
[ERROR] Tests run: 3, Failures: 1, Errors: 1, Skipped: 0
[INFO] Tests run: 2, Failures: 0, Errors: 0, Skipped: 1
[INFO] BUILD FAILURE
"""

MAVEN_OFFLINE = """\
[ERROR] Failed to execute goal on project shop: Could not resolve dependencies for project com.shop:shop:jar:1.0:
[ERROR] Cannot access central (https://repo.maven.apache.org/maven2) in offline mode and the artifact com.google.guava:guava:jar:33.0.0-jre has not been downloaded from it before.
[INFO] BUILD FAILURE
"""

GRADLE = """\
> Task :core:test

CalcTest > adds() PASSED

CalcTest > addsNegative() FAILED
    org.opentest4j.AssertionFailedError at CalcTest.java:14
HAUNTOPS-SUMMARY tests=2 passed=1 failed=1 skipped=0

> Task :api:test
ApiTest > ok() SKIPPED
HAUNTOPS-SUMMARY tests=1 passed=0 failed=0 skipped=1

BUILD FAILED in 4s
"""

GRADLE_OFFLINE = """\
> Could not resolve all files for configuration ':testRuntimeClasspath'.
   > Could not resolve com.google.guava:guava:33.0.0-jre.
      > No cached version of com.google.guava:guava:33.0.0-jre available for offline mode.
BUILD FAILED in 2s
"""


def test_dotnet_packages_missing_offline_are_named_once() -> None:
    counts, failed, notes = parsers.dotnet(DOTNET_MISSING)
    assert counts is None and failed == []
    assert notes == [f"Not in the sandbox's offline NuGet packages: {p}." for p in ("NUnit (>= 99.0.0)", "Shop.Internal", "Shop.Core")]


def test_dotnet_names_substituted_versions_and_failed_tests_with_spaces() -> None:
    counts, failed, notes = parsers.dotnet(DOTNET_SUBSTITUTED)
    assert counts == {"passed": 1, "failed": 3, "skipped": 0, "total": 4}
    assert failed == ["Adds (1,1,3)", "Adds(1,1,3)", 'Says("a b [c]")']
    assert notes == ["The offline version differs from the requested one for: NUnit (asked for >= 4.3.2, used 4.6.1)."]


def test_jest() -> None:
    counts, failed, _ = parsers.jest(JEST)
    assert counts == {"passed": 2, "failed": 1, "skipped": 1, "total": 4}
    assert failed == ["math › adds negative"]


def test_jest_suite_that_did_not_run_gives_no_counts() -> None:
    counts, failed, notes = parsers.jest(JEST_SUITE_BROKEN)
    assert counts is None and failed == []
    assert any("no tests ran" in n for n in notes)


def test_vitest() -> None:
    counts, failed, _ = parsers.vitest(VITEST)
    assert counts == {"passed": 2, "failed": 1, "skipped": 1, "total": 4}
    assert failed == ["src/sum.test.ts > math > adds negative"]


def test_mocha() -> None:
    counts, failed, _ = parsers.mocha(MOCHA)
    assert counts == {"passed": 1, "failed": 1, "skipped": 1, "total": 3}
    assert failed == ["math adds negative"]


def test_go() -> None:
    counts, failed, notes = parsers.go(GO)
    assert counts == {"passed": 1, "failed": 1, "skipped": 1, "total": 3}
    assert failed == ["TestSub"]
    assert notes == []


def test_go_build_failure_gives_no_counts_and_says_so() -> None:
    counts, failed, notes = parsers.go(GO_BUILD_FAILED)
    assert counts is None and failed == []
    assert notes == ["1 Go package(s) failed to build, so their tests did not run."]


def test_go_modules_missing_offline_are_named() -> None:
    counts, _, notes = parsers.go(GO_MISSING)
    assert counts is None
    assert notes[1:] == [f"Not in the sandbox's offline Go module cache: {m}." for m in (
        "github.com/google/uuid@v1.6.0", "golang.org/x/sync/errgroup", "github.com/google/go-cmp@v0.5.0")]


def test_maven_sums_module_results_and_ignores_per_class_lines() -> None:
    counts, failed, _ = parsers.maven(MAVEN)
    assert counts == {"passed": 2, "failed": 2, "skipped": 1, "total": 5}
    assert failed == ["CalcTest.addsNegative", "CalcTest.divides"]


def test_maven_offline_dependency_is_named() -> None:
    counts, _, notes = parsers.maven(MAVEN_OFFLINE)
    assert counts is None
    assert notes == ["Not in the sandbox's offline Maven repository: com.google.guava:guava:jar:33.0.0-jre."]


def test_gradle() -> None:
    counts, failed, _ = parsers.gradle(GRADLE)
    assert counts == {"passed": 1, "failed": 1, "skipped": 1, "total": 3}
    assert failed == ["CalcTest.addsNegative()"]


def test_gradle_testng_names_leave_out_the_suite_gradle_adds() -> None:
    _, failed, _ = parsers.gradle("Gradle suite > Gradle test > com.shop.CalcTest > addsNegative FAILED\n")
    assert failed == ["com.shop.CalcTest.addsNegative"]


def test_gradle_offline_dependency_is_named() -> None:
    counts, _, notes = parsers.gradle(GRADLE_OFFLINE)
    assert counts is None
    assert notes == ["Not in the sandbox's offline Gradle cache: com.google.guava:guava:33.0.0-jre."]


@pytest.mark.parametrize("name", ["jest", "vitest", "mocha", "go", "maven", "gradle"])
def test_empty_or_unrelated_output_gives_no_counts(name: str) -> None:
    parse = getattr(parsers, name)
    assert parse("")[0] is None
    assert parse("Segmentation fault (core dumped)\n")[0] is None


HOSTILE = [
    "\n" * 2_000_000,
    " " * 2_000_000,
    "  ● a" + " " * 1_999_000 + "x",
    "a > " * 500_000,
    ("x" * 100_000 + "\n") * 20,
    "--- " * 500_000,
    "[ERROR]   " + "a." * 999_000,
    ("  Failed " + "a [" * 1_300 + "\n") * 500,
    ("warning NU1603" + "depends on x (" * 280 + "\n") * 500,
    ("error NU1100: Unable to resolve " * 125 + "\n") * 500,
]


@pytest.mark.parametrize("name", ["dotnet", "pytest", "jest", "vitest", "mocha", "go", "maven", "gradle"])
def test_parsers_stay_fast_on_two_megabytes_of_hostile_output(name: str) -> None:
    import time

    parse = getattr(parsers, name)
    for text in HOSTILE:
        started = time.monotonic()
        parse(text)
        assert time.monotonic() - started < 2.0, f"{name} took too long on {text[:20]!r}"


def test_summaries_on_very_long_lines_are_still_found_on_normal_lines() -> None:
    noisy = "x" * 50_000 + "\n" + JEST
    assert parsers.jest(noisy)[0] == {"passed": 2, "failed": 1, "skipped": 1, "total": 4}
