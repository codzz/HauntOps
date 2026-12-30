"""
Decides whether a failing test raised the error of the incident.

Fixed rules, no model, and only proof counts: the failure block of a test the run reports as failed, and the raw log
messages, must show the same error type, the same complete message and a stack frame in the same function at the same
line. Whatever differs, is missing or cannot be read is no match. The formats read are pytest, dotnet test and Jest.
"""

from __future__ import annotations

import re
from collections.abc import Iterator, Sequence
from dataclasses import dataclass
from typing import Any

from hauntops_worker.analyzers import extract_frames
from hauntops_worker.outside_cause import find_outside_failure
from hauntops_worker.safety import redact, truncate


@dataclass(frozen=True)
class Frame:
    path: str
    function: str  # the last part of its name
    line: int


@dataclass(frozen=True)
class RaisedError:
    type: str  # without its namespace
    message: str
    frames: tuple[Frame, ...]


_ERROR = re.compile(r"(?:[\w$]+[.+])*(?P<type>[A-Za-z_$][\w$]*)\s*:\s+(?P<message>\S.*)")
_PYTEST_HEADER = re.compile(r"_+ (?P<name>(?!_).+) _+$")
_PYTEST_END = re.compile(r"_+ (?!_).+ _+$|={3,} |-{3,} Captured ")
_PYTEST_FRAME = re.compile(r"(?P<path>\S.*?\.py):(?P<line>\d{1,9}):(?: in (?P<function>\w+)$| \w|$)")
_PYTEST_DEF = re.compile(r"[> ] +(?:async )?def (?P<name>\w+)")
_DOTNET_HEADER = re.compile(r"[ \t]+Failed (?P<name>.+) \[[^\[\]]+\]$")
_DOTNET_END = re.compile(r"  (?:Passed|Failed|Skipped) |\S")
_JEST_HEADER = re.compile(r"  ● (?P<name>.+)$")
_JEST_END = re.compile(r"  ● |\S")


def _blocks(lines: Sequence[str], header: re.Pattern[str], end: re.Pattern[str], names: set[str]) -> Iterator[list[str]]:
    """The lines below the header of each named test, up to the next header or the end of the failure."""
    for at, line in enumerate(lines):
        match = header.match(line)
        if match is None or match["name"].strip() not in names:
            continue
        stop = next((i for i in range(at + 1, len(lines)) if end.match(lines[i])), len(lines))
        yield list(lines[at + 1:stop])


def _raised(text: str, frames: Sequence[Frame]) -> list[RaisedError]:
    # The sandbox has no network: a failed call to another system there says nothing about production.
    match = None if find_outside_failure(text) else _ERROR.fullmatch(text.strip())
    return [RaisedError(match["type"], match["message"], tuple(frames))] if match and frames else []


def _frames(text: str) -> list[Frame]:
    """Stack frames that name their file, function and line."""
    return [Frame(f.path.replace("\\", "/"), re.findall(r"[\w$]+", f.symbol)[-1], f.line) for f in extract_frames(text)
            if f.path and f.line and f.symbol and re.search(r"[\w$]", f.symbol)]


def _pytest(lines: Sequence[str], failed: Sequence[str]) -> Iterator[RaisedError]:
    """pytest prints each function down to the line that failed, then "path:line:". The error lines start with "E"."""
    names = {".".join(name.split("::")[1:]) for name in failed}
    for block in _blocks(lines, _PYTEST_HEADER, _PYTEST_END, names):
        frames: list[Frame] = []
        function = None
        for line in block:
            if match := _PYTEST_FRAME.match(line):
                if name := match["function"] or function:
                    frames.append(Frame(match["path"].replace("\\", "/"), name, int(match["line"])))
                function = None
            elif function is None and (match := _PYTEST_DEF.match(line)):
                function = match["name"]
        errors = [line[1:] for line in block if line.startswith("E ")]
        if len(errors) == 1:  # more lines are a chain of errors or a longer message
            yield from _raised(errors[0], frames)


def _dotnet(lines: Sequence[str], failed: Sequence[str]) -> Iterator[RaisedError]:
    for block in _blocks(lines, _DOTNET_HEADER, _DOTNET_END, set(failed)):
        labels = [line.strip() for line in block[:3]]
        if len(block) > 3 and labels[0] == "Error Message:" and labels[2] == "Stack Trace:":
            trace = "\n".join(line for line in block[3:] if line.lstrip().startswith("at "))
            yield from _raised(labels[1], _frames(trace))


def _jest(lines: Sequence[str], failed: Sequence[str]) -> Iterator[RaisedError]:
    for block in _blocks(lines, _JEST_HEADER, _JEST_END, set(failed)):
        if len(block) > 3 and not block[0] and block[1] and not block[2]:  # a message of one line between blank lines
            trace = "\n".join(line for line in block[3:] if line.lstrip().startswith("at "))
            yield from _raised(block[1], _frames(trace))


_READERS = {"pytest": _pytest, "dotnet-test": _dotnet, "jest": _jest}


def errors_of_failed_tests(output: str, runner: str, target: str, failed_tests: Sequence[str]) -> list[RaisedError]:
    """The errors that ended the failed tests, for the test tools whose output can be read; otherwise none."""
    reader = _READERS.get(runner)
    if reader is None:
        return []
    errors = list(reader([line.rstrip() for line in output.splitlines()], failed_tests))
    if runner != "jest" or not target:
        return errors
    # Jest names files relative to the folder it ran in, the other tools relative to the repository or in full.
    return [RaisedError(e.type, e.message, tuple(f if _absolute(f.path) else Frame(f"{target}/{f.path}", f.function, f.line)
                                                 for f in e.frames)) for e in errors]


def _absolute(path: str) -> bool:
    return re.match(r"/|[A-Za-z]:", path) is not None


def _is_file(path: str, repo_path: str) -> bool:
    """Whether a path in test output is this repository file, and not one of an installed package."""
    if "node_modules/" in path and "node_modules/" not in repo_path:
        return False
    return path == repo_path or (_absolute(path) and path.endswith("/" + repo_path))


def _same_place(logged: Frame, tested: Frame, repo_path: str) -> bool:
    """The deployed folder can differ from the repository's, so the file name and its folder must agree."""
    tail = repo_path.split("/")[-2:]
    return (logged.function == tested.function and logged.line == tested.line and logged.path.split("/")[-len(tail):] == tail
            and ("node_modules/" in repo_path or "node_modules/" not in logged.path))


def _logs_error(message: str, error: RaisedError, place: Frame, repo_path: str) -> bool:
    """Whether a raw log message holds the whole error, up to the end of a line or a stack frame, and a frame at the place."""
    text = re.compile(rf"(?<![\w$]){re.escape(error.type)}\s*:\s+{re.escape(error.message)}(?=\s*$|\s+at\s+[^\s()]+\()", re.MULTILINE)
    return text.search(message) is not None and any(_same_place(f, place, repo_path) for f in _frames(message))


def incident_errors(errors: Sequence[RaisedError], logs: Sequence[tuple[str, Sequence[str]]],
                    symbols: Sequence[tuple[str, str]]) -> list[dict[str, Any]]:
    """
    Which log evidence (id, raw messages) a test error explains, in which of the symbols (qualified name, path). Every
    message of the evidence must show the error: records are grouped by a pattern that hides quoted names and numbers.
    The error text returned is redacted.
    """
    return [{"logEvidenceId": evidence_id, "symbol": name, "error": truncate(redact(f"{error.type}: {error.message}"), 300)}
            for error in errors for name, path in symbols for evidence_id, messages in logs
            if messages and any(
                place.function == re.split(r"[^\w$]+", name)[-1] and _is_file(place.path, path)
                and all(_logs_error(message, error, place, path) for message in messages) for place in error.frames)]
