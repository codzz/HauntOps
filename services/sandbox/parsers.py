"""
Test result parsers, one per runner. Each takes the combined output of a run and returns
(counts or None, failed test names, notes). Counts are None whenever the tool printed no result summary or reported
that no tests ran, so a build failure or a crash is never read as "nothing failed".

Output is untrusted and up to 2 MB. Parsing goes line by line, lines longer than MAX_LINE are skipped, and every
pattern is anchored to one line without nested or competing quantifiers, so the time stays linear in the output size.
"""

from __future__ import annotations

import re
from collections.abc import Iterator

Counts = dict[str, int]
Parsed = tuple[Counts | None, list[str], list[str]]

MAX_FAILED_NAMES = 50
MAX_LINE = 4096


def _lines(output: str) -> Iterator[str]:
    """Lines up to MAX_LINE long, right-stripped; a run of blank lines comes out as one."""
    blank = False
    for line in output.splitlines():
        if len(line) > MAX_LINE:
            continue
        line = line.rstrip()
        if not line:
            if blank:
                continue
            blank = True
        else:
            blank = False
        yield line


def _counts(passed: int, failed: int, skipped: int) -> Counts:
    return {"passed": passed, "failed": failed, "skipped": skipped, "total": passed + failed + skipped}


def _names(found: list[str]) -> list[str]:
    return sorted({n.strip() for n in found if n.strip()})[:MAX_FAILED_NAMES]


def _ran(counts: Counts | None, failed: list[str], notes: list[str]) -> Parsed:
    """A summary that reports zero tests means nothing ran: report no counts rather than zero failures."""
    if counts is not None and counts["total"] == 0:
        return None, failed, [*notes, "The test tool reported that no tests ran."]
    return counts, failed, notes


_NUMBER_WORD = re.compile(r"(\d+) ([A-Za-z]+)")


def _words(text: str, words: dict[str, str]) -> dict[str, int]:
    found = {"passed": 0, "failed": 0, "skipped": 0}
    for n, word in _NUMBER_WORD.findall(text):
        key = words.get(word)
        if key:
            found[key] += int(n)
    return found


# ---- .NET -----------------------------------------------------------------------------------------------------

_DOTNET_SUMMARY = re.compile(r"(?:Passed|Failed)!\s+-\s+Failed:\s+(\d+),\s+Passed:\s+(\d+),\s+Skipped:\s+(\d+),\s+Total:\s+(\d+)")
# Normal verbosity prints a block per test project: "Total tests: 2", then "Passed: 1", "Failed: 1", "Skipped: 0" lines.
_DOTNET_TOTAL = re.compile(r"Total tests: (\d+)$")
_DOTNET_COUNT = re.compile(r"[ \t]+(Passed|Failed|Skipped): (\d+)$")
_DOTNET_FAILED = re.compile(r"[ \t]+Failed (.+) \[[^\[\]]+\]$")  # names of data-driven tests can contain spaces
_NUGET_MISSING = re.compile(r"error NU1100: Unable to resolve '([^']+)'")
_NUGET_NOT_FOUND = re.compile(r"error NU110[12]: Unable to find package (\S+)")
# An older version than the cached one resolves to the cached one.
_NUGET_SUBSTITUTED = re.compile(r"depends on (\S+) \(([^()]+)\) but \S+ \S+ was not found\. \S+ (\S+) was resolved instead")


def _nuget_notes(lines: list[str]) -> list[str]:
    missing: list[str] = []
    substituted: list[str] = []
    for line in lines:
        if "error NU110" in line:
            if m := _NUGET_MISSING.search(line) or _NUGET_NOT_FOUND.search(line):
                missing.append(m.group(1).rstrip("."))
        elif "warning NU1603" in line and (m := _NUGET_SUBSTITUTED.search(line)):
            substituted.append(f"{m.group(1)} (asked for {m.group(2)}, used {m.group(3)})")
    notes = [f"Not in the sandbox's offline NuGet packages: {p}." for p in dict.fromkeys(missing)][:10]
    if substituted:
        notes.append("The offline version differs from the requested one for: " + ", ".join(list(dict.fromkeys(substituted))[:10]) + ".")
    return notes


def dotnet(output: str) -> Parsed:
    lines = list(_lines(output))
    totals = [0, 0, 0, 0]
    found = False
    for line in lines:  # one line per test project
        if "Total:" in line and (m := _DOTNET_SUMMARY.search(line)):
            found = True
            for i in range(4):
                totals[i] += int(m.group(i + 1))
    if not found:  # normal verbosity
        for i, line in enumerate(lines):
            m = _DOTNET_TOTAL.match(line)
            if not m:
                continue
            found = True
            parts: dict[str, str] = {}
            for follow in lines[i + 1:i + 4]:
                count = _DOTNET_COUNT.match(follow)
                if not count:
                    break
                parts[count.group(1)] = count.group(2)
            totals[0] += int(parts.get("Failed", 0))
            totals[1] += int(parts.get("Passed", 0))
            totals[2] += int(parts.get("Skipped", 0))
            totals[3] += int(m.group(1))
    failed = _names([m.group(1) for line in lines if (m := _DOTNET_FAILED.match(line))])
    notes = _nuget_notes(lines)
    if not found:
        return None, failed, notes
    return {"failed": totals[0], "passed": totals[1], "skipped": totals[2], "total": totals[3]}, failed, notes


# ---- pytest ---------------------------------------------------------------------------------------------------

_PYTEST_SUMMARY = re.compile(r"=*[ \t]*(\d+ [a-z]+(?:, \d+ [a-z]+)*) in [\d.]+s")
_PYTEST_FAILED = re.compile(r"FAILED (\S+)")
_PYTEST_WORDS = {"passed": "passed", "failed": "failed", "skipped": "skipped", "error": "failed", "errors": "failed",
                 "xfailed": "skipped", "xpassed": "passed"}


def pytest(output: str) -> Parsed:
    summary = None
    failed: list[str] = []
    for line in _lines(output):
        if m := _PYTEST_SUMMARY.match(line):
            summary = m.group(1)
        elif m := _PYTEST_FAILED.match(line):
            failed.append(m.group(1))
    if summary is None:
        return None, _names(failed), []
    counts = _words(summary, _PYTEST_WORDS)
    return _counts(counts["passed"], counts["failed"], counts["skipped"]), _names(failed), []


# ---- Node -----------------------------------------------------------------------------------------------------

_JEST_TESTS = re.compile(r"Tests:[ \t]+(.+)")
_JEST_FAILED = re.compile(r"[ \t]+● (.+)")
_JEST_WORDS = {"passed": "passed", "failed": "failed", "skipped": "skipped", "todo": "skipped", "pending": "skipped"}


def jest(output: str) -> Parsed:
    summary = None
    failed: list[str] = []
    broken = False
    for line in _lines(output):
        if m := _JEST_TESTS.match(line):
            summary = m.group(1)
        elif m := _JEST_FAILED.match(line):
            name = m.group(1).strip()
            if name == "Test suite failed to run":
                broken = True
            else:
                failed.append(name)
    if summary is None:
        return None, _names(failed), []
    found = _words(summary, _JEST_WORDS)
    notes = ["A Jest test suite failed to run; see the output tail."] if broken else []
    return _ran(_counts(found["passed"], found["failed"], found["skipped"]), _names(failed), notes)


_VITEST_TESTS = re.compile(r"[ \t]*Tests[ \t]+(.+) \(\d+\)$")
_VITEST_FAIL = re.compile(r"[ \t]*FAIL[ \t]+(\S.*)")


def vitest(output: str) -> Parsed:
    summary = None
    failed: list[str] = []
    for line in _lines(output):
        if m := _VITEST_TESTS.match(line):
            summary = m.group(1)
        elif (m := _VITEST_FAIL.match(line)) and " > " in m.group(1):
            failed.append(m.group(1))
    if summary is None:
        return None, _names(failed), []
    found = _words(summary, _JEST_WORDS)
    return _ran(_counts(found["passed"], found["failed"], found["skipped"]), _names(failed), [])


_MOCHA_COUNT = re.compile(r"[ \t]+(\d+) (passing|failing|pending)\b")
_MOCHA_NUMBERED = re.compile(r"[ \t]+\d+\) (.+)")


def mocha(output: str) -> Parsed:
    lines = list(_lines(output))
    found = {"passing": 0, "failing": 0, "pending": 0}
    seen = False
    start = None
    for i, line in enumerate(lines):
        if m := _MOCHA_COUNT.match(line):
            seen = True
            found[m.group(2)] += int(m.group(1))
            if m.group(2) == "failing" and start is None:
                start = i + 1
    names: list[str] = []
    i = start if start is not None else len(lines)
    while i < len(lines):
        m = _MOCHA_NUMBERED.match(lines[i])
        i += 1
        if not m:
            continue
        parts = [m.group(1).strip()]
        while not parts[-1].endswith(":") and i < len(lines) and len(parts) < 6 and lines[i].strip():
            parts.append(lines[i].strip())
            i += 1
        names.append(" ".join(parts).rstrip(":"))
    if not seen:
        return None, _names(names), []
    return _ran(_counts(found["passing"], found["failing"], found["pending"]), _names(names), [])


# ---- Go -------------------------------------------------------------------------------------------------------

_GO_RESULT = re.compile(r"[ \t]*--- (PASS|FAIL|SKIP): (\S+)")
_GO_BUILD_FAILED = re.compile(r"FAIL[ \t]+\S+ \[(?:build|setup) failed\]")
_GO_TOO_NEW = re.compile(r"requires go >= (\S+) \(running go ([^;\s]+);")
_GO_DOWNLOADING = re.compile(r"go: downloading (\S+) (\S+)$")  # printed only for modules that are not in the offline cache
_GO_LOOKUP = ": module lookup disabled by GOPROXY=off"


def go(output: str) -> Parsed:
    found = {"PASS": 0, "FAIL": 0, "SKIP": 0}
    failed: list[str] = []
    broken = 0
    too_new = None
    missing: list[str] = []
    for line in _lines(output):
        if m := _GO_RESULT.match(line):
            found[m.group(1)] += 1
            if m.group(1) == "FAIL":
                failed.append(m.group(2))
        elif _GO_BUILD_FAILED.match(line):
            broken += 1
        elif too_new is None and "requires go >=" in line:
            too_new = _GO_TOO_NEW.search(line)
        elif m := _GO_DOWNLOADING.match(line):
            missing.append(f"{m.group(1)}@{m.group(2)}")
        elif _GO_LOOKUP in line and (module := line.split(_GO_LOOKUP, 1)[0].rsplit(" ", 1)[-1]):
            missing.append(module)
    notes = [f"{broken} Go package(s) failed to build, so their tests did not run."] if broken else []
    notes += [f"Not in the sandbox's offline Go module cache: {name}." for name in dict.fromkeys(missing)][:10]
    if too_new:
        notes.append(f"The repository needs Go {too_new.group(1)}; the sandbox has Go {too_new.group(2)} and cannot download another.")
    if not any(found.values()):
        return None, [], notes
    return _ran(_counts(found["PASS"], found["FAIL"], found["SKIP"]), _names(failed), notes)


# ---- Java -----------------------------------------------------------------------------------------------------

_MAVEN_TOTAL = re.compile(r"\[(?:INFO|WARNING|ERROR)\] Tests run: (\d+), Failures: (\d+), Errors: (\d+), Skipped: (\d+)$")
_MAVEN_FAILED = re.compile(r"\[ERROR\] {3}([\w$]+(?:\.[\w$]+)+)")
_MAVEN_OFFLINE = re.compile(r"in offline mode and the artifact (\S+) has not been downloaded")


def maven(output: str) -> Parsed:
    totals: list[tuple[int, int, int, int]] = []
    failed: list[str] = []
    offline: list[str] = []
    for line in _lines(output):
        if m := _MAVEN_TOTAL.match(line):
            totals.append((int(m.group(1)), int(m.group(2)), int(m.group(3)), int(m.group(4))))
        elif m := _MAVEN_FAILED.match(line):
            failed.append(m.group(1))
        elif "offline mode" in line and (m := _MAVEN_OFFLINE.search(line)):
            offline.append(m.group(1))
    notes = [f"Not in the sandbox's offline Maven repository: {a}." for a in dict.fromkeys(offline)][:10]
    if not totals:
        return None, _names(failed), notes
    run = sum(t[0] for t in totals)
    bad = sum(t[1] + t[2] for t in totals)
    skipped = sum(t[3] for t in totals)
    return _ran(_counts(run - bad - skipped, bad, skipped), _names(failed), notes)


_GRADLE_SUMMARY = re.compile(r"HAUNTOPS-SUMMARY tests=(\d+) passed=(\d+) failed=(\d+) skipped=(\d+)$")
_GRADLE_OFFLINE = re.compile(r"No cached version of (\S+) available for offline mode")
_GRADLE_TESTNG = "Gradle suite > Gradle test > "  # Gradle's own names for the suite and test it wraps TestNG classes in


def gradle(output: str) -> Parsed:
    summaries: list[tuple[int, int, int]] = []
    failed: list[str] = []
    offline: list[str] = []
    for line in _lines(output):
        if m := _GRADLE_SUMMARY.match(line):
            summaries.append((int(m.group(2)), int(m.group(3)), int(m.group(4))))
        elif line.endswith(" FAILED") and not line.startswith((" ", "\t", ">")) and " > " in line:
            failed.append(".".join(p.strip() for p in line[: -len(" FAILED")].removeprefix(_GRADLE_TESTNG).split(" > ")))
        elif "offline mode" in line and (m := _GRADLE_OFFLINE.search(line)):
            offline.append(m.group(1))
    notes = [f"Not in the sandbox's offline Gradle cache: {a}." for a in dict.fromkeys(offline)][:10]
    if not summaries:
        return None, _names(failed), notes
    return _ran(_counts(sum(s[0] for s in summaries), sum(s[1] for s in summaries), sum(s[2] for s in summaries)),
                _names(failed), notes)
