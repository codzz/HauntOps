"""
HauntOps test sandbox.

Runs a repository's own tests for one commit and reports the result. It is reached only by the worker over an
internal network with no internet access, so tests cannot download anything or call out.

Rules enforced here (contracts/sandbox-run-request.schema.json and docs/sandbox.md):
- Only allowlisted runners. The runner id selects a fixed argument list; callers never send a command line.
- The archive is a gzip tar of one commit. Absolute paths, '..', links and special files are rejected.
- One run at a time, a wall-clock timeout that kills the whole process group, capped archive and output sizes.
- The child gets a minimal environment with no credentials (there are none in this container).

Standard library only, so the image needs nothing beyond the test toolchains.
"""

from __future__ import annotations

import base64
import binascii
import io
import json
import os
import re
import shutil
import signal
import subprocess
import sys
import tarfile
import tempfile
import threading
import time
import uuid
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path, PurePosixPath
from typing import Any

MAX_BODY_BYTES = 72 * 1024 * 1024
MAX_ARCHIVE_BYTES = 50 * 1024 * 1024
MAX_UNPACKED_BYTES = 300 * 1024 * 1024
MAX_FILES = 20_000
MAX_OUTPUT_BYTES = 2 * 1024 * 1024
TAIL_CHARS = 12_000
RUN_TIMEOUT_SECONDS = int(os.environ.get("SANDBOX_RUN_TIMEOUT_SECONDS", "240"))
QUEUE_WAIT_SECONDS = 300
WORK_ROOT = Path(os.environ.get("SANDBOX_WORK_DIR", tempfile.gettempdir()))

_TARGET = re.compile(r"^(?!/)(?!.*\.\.)(?!-)[A-Za-z0-9_./ -]*$")
_LOCK = threading.Semaphore(1)

# NuGet sources are cleared so restore can only use packages already in the image.
NUGET_CONFIG = """<?xml version="1.0" encoding="utf-8"?>
<configuration>
  <packageSources><clear /></packageSources>
</configuration>
"""

RUNNERS: dict[str, dict[str, Any]] = {
    "dotnet-test": {
        "argv": lambda target: ["dotnet", "test", *( [target] if target else [] ), "--nologo",
                                "--logger", "console;verbosity=normal", "-p:TreatWarningsAsErrors=false"],
        "limitation": "Only packages pre-restored in the sandbox image are available; the sandbox has no network.",
    },
    "pytest": {
        "argv": lambda target: [sys.executable, "-m", "pytest", "-q", "-rf", "-p", "no:cacheprovider", *([target] if target else [])],
        "limitation": "Only the Python standard library and pytest are installed; the sandbox has no network.",
    },
}


class Rejected(Exception):
    pass


# ---- request validation and archive handling ------------------------------------------------------------------


def validate(body: dict[str, Any]) -> tuple[str, str, str, bytes]:
    allowed = {"schemaVersion", "runId", "runner", "target", "archive"}
    if not isinstance(body, dict) or set(body) != allowed:
        raise Rejected("Request must have exactly schemaVersion, runId, runner, target and archive.")
    if body["schemaVersion"] != 1:
        raise Rejected("Unsupported schemaVersion.")
    try:
        run_id = str(uuid.UUID(str(body["runId"])))
    except ValueError:
        raise Rejected("runId must be a UUID.") from None
    runner, target = body["runner"], body["target"]
    if runner not in RUNNERS:
        raise Rejected(f"Runner is not allowlisted. Allowed: {', '.join(sorted(RUNNERS))}.")
    if not isinstance(target, str) or len(target) > 500 or not _TARGET.fullmatch(target):
        raise Rejected("Target must be a repository-relative path without '..'.")
    if not isinstance(body["archive"], str):
        raise Rejected("archive must be a base64 string.")
    try:
        archive = base64.b64decode(body["archive"], validate=True)
    except (binascii.Error, ValueError):
        raise Rejected("archive is not valid base64.") from None
    if len(archive) > MAX_ARCHIVE_BYTES:
        raise Rejected(f"archive is larger than {MAX_ARCHIVE_BYTES // (1024 * 1024)} MB.")
    return run_id, runner, target, archive


def extract(archive: bytes, dest: Path) -> int:
    """Extract a gzip tar into dest, refusing anything that could escape it. Returns the number of files."""
    files = 0
    unpacked = 0
    try:
        with tarfile.open(fileobj=io.BytesIO(archive), mode="r:gz") as tar:
            members = tar.getmembers()
            for m in members:
                name = PurePosixPath(m.name)
                if name.is_absolute() or ".." in name.parts or m.name.startswith(("/", "\\")) or "\\" in m.name:
                    raise Rejected(f"Archive entry {m.name[:200]!r} escapes the work directory.")
                if not (m.isfile() or m.isdir()):
                    raise Rejected(f"Archive entry {m.name[:200]!r} is a link or special file.")
                if m.isfile():
                    files += 1
                    unpacked += m.size
                if files > MAX_FILES or unpacked > MAX_UNPACKED_BYTES:
                    raise Rejected("Archive is too large once unpacked.")
            for m in members:
                target = dest / m.name
                if m.isdir():
                    target.mkdir(parents=True, exist_ok=True)
                    continue
                target.parent.mkdir(parents=True, exist_ok=True)
                source = tar.extractfile(m)
                if source is None:
                    continue
                with source, open(target, "wb") as out:
                    shutil.copyfileobj(source, out)
    except (tarfile.TarError, EOFError, OSError) as ex:
        raise Rejected(f"archive is not a readable gzip tar ({type(ex).__name__}).") from None
    return files


# ---- result parsing -----------------------------------------------------------------------------------------

_DOTNET_SUMMARY = re.compile(r"(?:Passed|Failed)!\s+-\s+Failed:\s+(\d+),\s+Passed:\s+(\d+),\s+Skipped:\s+(\d+),\s+Total:\s+(\d+)")
# Normal verbosity prints a block per test project: "Total tests: 2", then "Passed: 1", "Failed: 1", "Skipped: 0" lines.
_DOTNET_TOTAL = re.compile(r"^Total tests: (\d+)\s*$", re.MULTILINE)
_DOTNET_COUNT = re.compile(r"^\s+(Passed|Failed|Skipped): (\d+)\s*$")
_DOTNET_FAILED = re.compile(r"^\s+Failed (\S+) \[", re.MULTILINE)
_PYTEST_SUMMARY = re.compile(r"^=*\s*((?:\d+ \w+(?:, )?)+) in [\d.]+s", re.MULTILINE)
_PYTEST_FAILED = re.compile(r"^FAILED (\S+)", re.MULTILINE)


def parse_counts(runner: str, output: str) -> tuple[dict[str, int] | None, list[str]]:
    if runner == "dotnet-test":
        totals = [0, 0, 0, 0]
        found = False
        for m in _DOTNET_SUMMARY.finditer(output):  # one line per test project
            found = True
            for i in range(4):
                totals[i] += int(m.group(i + 1))
        if not found:  # normal verbosity
            for m in _DOTNET_TOTAL.finditer(output):
                found = True
                parts: dict[str, str] = {}
                for line in output[m.end():].lstrip("\n").splitlines()[:3]:
                    count = _DOTNET_COUNT.match(line)
                    if not count:
                        break
                    parts[count.group(1)] = count.group(2)
                totals[0] += int(parts.get("Failed", 0))
                totals[1] += int(parts.get("Passed", 0))
                totals[2] += int(parts.get("Skipped", 0))
                totals[3] += int(m.group(1))
        failed_names = sorted(set(_DOTNET_FAILED.findall(output)))[:50]
        if not found:
            return None, failed_names
        return {"failed": totals[0], "passed": totals[1], "skipped": totals[2], "total": totals[3]}, failed_names
    summaries = _PYTEST_SUMMARY.findall(output)
    failed_names = sorted(set(_PYTEST_FAILED.findall(output)))[:50]
    if not summaries:
        return None, failed_names
    counts = {"passed": 0, "failed": 0, "skipped": 0}
    for part in summaries[-1].split(", "):
        n, word = part.split(" ", 1)
        key = {"passed": "passed", "failed": "failed", "skipped": "skipped", "error": "failed", "errors": "failed",
               "xfailed": "skipped", "xpassed": "passed"}.get(word.strip())
        if key:
            counts[key] += int(n)
    return {**counts, "total": counts["passed"] + counts["failed"] + counts["skipped"]}, failed_names


def classify(exit_code: int | None, timed_out: bool, tests: dict[str, int] | None) -> str:
    if timed_out:
        return "timed_out"
    if tests is None:
        return "error" if exit_code != 0 else ("passed" if exit_code == 0 else "error")
    if tests["failed"] > 0:
        return "failed"
    return "passed" if exit_code == 0 else "error"


# ---- execution ----------------------------------------------------------------------------------------------


def _limits() -> None:  # runs in the child before exec (POSIX only)
    import resource

    os.setsid()
    # No RLIMIT_FSIZE: .NET sizes a shared-memory file with ftruncate for its W^X mapping and is killed by SIGXFSZ.
    # Disk use is capped by the size of the /work and /tmp tmpfs mounts instead.
    resource.setrlimit(resource.RLIMIT_CORE, (0, 0))


def execute(runner: str, target: str, workdir: Path) -> tuple[int | None, bool, str, int]:
    (workdir / "NuGet.Config").write_text(NUGET_CONFIG, encoding="utf-8")
    home = workdir / ".sandbox-home"
    home.mkdir(exist_ok=True)
    env = {
        "PATH": os.environ.get("PATH", "/usr/local/bin:/usr/bin:/bin"), "HOME": str(home), "DOTNET_CLI_HOME": str(home),
        "DOTNET_NOLOGO": "1", "DOTNET_CLI_TELEMETRY_OPTOUT": "1", "DOTNET_SKIP_FIRST_TIME_EXPERIENCE": "1",
        "NUGET_PACKAGES": os.environ.get("NUGET_PACKAGES", str(home / "nuget")), "PYTHONDONTWRITEBYTECODE": "1",
        "LANG": "C.UTF-8", "CI": "true",
        # No long-lived build servers: every process of a run must end with the run.
        "MSBUILDDISABLENODEREUSE": "1", "DOTNET_CLI_USE_MSBUILD_SERVER": "0", "UseSharedCompilation": "false",
    }
    argv = RUNNERS[runner]["argv"](target)
    started = time.monotonic()
    proc = subprocess.Popen(argv, cwd=workdir, env=env, stdin=subprocess.DEVNULL, stdout=subprocess.PIPE,
                            stderr=subprocess.STDOUT, preexec_fn=_limits if os.name == "posix" else None)  # noqa: PLW1509
    chunks: list[bytes] = []
    size = 0

    def pump() -> None:
        nonlocal size
        assert proc.stdout is not None
        for line in proc.stdout:
            size += len(line)
            if size <= MAX_OUTPUT_BYTES:
                chunks.append(line)

    reader = threading.Thread(target=pump, daemon=True)
    reader.start()
    timed_out = False
    try:
        proc.wait(timeout=RUN_TIMEOUT_SECONDS)
    except subprocess.TimeoutExpired:
        timed_out = True
        if os.name == "posix":
            os.killpg(proc.pid, signal.SIGKILL)
        else:
            proc.kill()
        proc.wait()
    if os.name == "posix":  # anything the tests left running in the run's process group
        try:
            os.killpg(proc.pid, signal.SIGKILL)
        except (ProcessLookupError, PermissionError):
            pass
    reader.join(timeout=5)
    output = b"".join(chunks).decode("utf-8", "replace")
    if size > MAX_OUTPUT_BYTES:
        output += f"\n[output truncated after {MAX_OUTPUT_BYTES} bytes]"
    return (None if timed_out else proc.returncode), timed_out, output, int((time.monotonic() - started) * 1000)


def run(body: dict[str, Any]) -> dict[str, Any]:
    started = time.monotonic()
    run_id = str(body.get("runId", "")) if isinstance(body, dict) else ""
    try:
        run_id, runner, target, archive = validate(body)
    except Rejected as ex:
        return result(run_id or "00000000-0000-0000-0000-000000000000", "rejected", None, started, None, [], "", [str(ex)])
    if not _LOCK.acquire(timeout=QUEUE_WAIT_SECONDS):
        return result(run_id, "rejected", None, started, None, [], "", ["The sandbox is busy with another run."])
    workdir = Path(tempfile.mkdtemp(prefix=f"run-{run_id}-", dir=WORK_ROOT))
    try:
        try:
            extract(archive, workdir)
        except Rejected as ex:
            return result(run_id, "rejected", None, started, None, [], "", [str(ex)])
        if target and not (workdir / target).exists():
            return result(run_id, "rejected", None, started, None, [], "", [f"Target {target!r} does not exist at this commit."])
        exit_code, timed_out, output, _ = execute(runner, target, workdir)
        tests, failed = parse_counts(runner, output)
        limitations = [RUNNERS[runner]["limitation"]]
        if timed_out:
            limitations.append(f"The run was stopped after {RUN_TIMEOUT_SECONDS} seconds.")
        if tests is None and not timed_out:
            limitations.append(f"The test tool exited with code {exit_code} without printing a result summary; see the output tail.")
        return result(run_id, classify(exit_code, timed_out, tests), exit_code, started, tests, failed, output, limitations)
    finally:
        shutil.rmtree(workdir, ignore_errors=True)
        _LOCK.release()


def result(run_id: str, status: str, exit_code: int | None, started: float, tests: dict[str, int] | None,
           failed: list[str], output: str, limitations: list[str]) -> dict[str, Any]:
    return {
        "schemaVersion": 1, "runId": run_id, "status": status, "exitCode": exit_code,
        "durationMs": int((time.monotonic() - started) * 1000), "tests": tests,
        "failedTests": [f[:500] for f in failed][:50], "outputTail": output[-TAIL_CHARS:],
        "limitations": [lim[:1000] for lim in limitations][:20],
    }


# ---- HTTP -----------------------------------------------------------------------------------------------------


class Handler(BaseHTTPRequestHandler):
    server_version = "hauntops-sandbox/1"

    def _send(self, status: int, payload: dict[str, Any]) -> None:
        data = json.dumps(payload).encode("utf-8")
        self.send_response(status)
        self.send_header("Content-Type", "application/json")
        self.send_header("Content-Length", str(len(data)))
        self.end_headers()
        self.wfile.write(data)

    def do_GET(self) -> None:  # noqa: N802
        if self.path == "/health":
            self._send(200, {"status": "ok", "runners": sorted(RUNNERS)})
        else:
            self._send(404, {"error": "not found"})

    def do_POST(self) -> None:  # noqa: N802
        if self.path != "/v1/runs":
            self._send(404, {"error": "not found"})
            return
        length = int(self.headers.get("Content-Length") or 0)
        if length <= 0 or length > MAX_BODY_BYTES:
            self._send(413, {"error": "request body missing or too large"})
            return
        try:
            body = json.loads(self.rfile.read(length))
        except (json.JSONDecodeError, UnicodeDecodeError):
            self._send(400, {"error": "body is not JSON"})
            return
        self._send(200, run(body))

    def log_message(self, fmt: str, *args: Any) -> None:  # request lines only; bodies are never logged
        print(f"{self.address_string()} {fmt % args}", flush=True)


def main() -> None:
    WORK_ROOT.mkdir(parents=True, exist_ok=True)
    port = int(os.environ.get("SANDBOX_PORT", "8090"))
    print(f"HauntOps sandbox listening on :{port}; runners: {', '.join(sorted(RUNNERS))}", flush=True)
    ThreadingHTTPServer(("0.0.0.0", port), Handler).serve_forever()  # noqa: S104 - internal network only


if __name__ == "__main__":
    main()
