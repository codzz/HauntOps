"""
HauntOps test sandbox.

Runs a repository's own tests for one commit and reports the result. It is reached only by the worker over an
internal network with no internet access, so tests cannot download anything or call out.

Rules enforced here (contracts/sandbox-run-request.schema.json and docs/sandbox.md):
- Only allowlisted runners. The runner id selects a fixed argument list; callers never send a command line.
- A runner whose toolchain is not in this image is refused, with the reason (the light image has only .NET and Python).
- The archive is a gzip tar of one commit. Absolute paths, '..', links and special files are rejected.
- SANDBOX_MAX_CONCURRENT runs at a time (default 1), a wall-clock timeout that kills the whole process group, capped archive and output sizes.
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
from collections.abc import Callable, Mapping
from dataclasses import dataclass
from typing import Any

sys.path.insert(0, str(Path(__file__).resolve().parent))
import deps  # noqa: E402
import parsers  # noqa: E402

MAX_BODY_BYTES = 72 * 1024 * 1024
MAX_ARCHIVE_BYTES = 50 * 1024 * 1024
MAX_UNPACKED_BYTES = 300 * 1024 * 1024
MAX_FILES = 20_000
MAX_OUTPUT_BYTES = 2 * 1024 * 1024
TAIL_CHARS = 12_000
RUN_TIMEOUT_SECONDS = int(os.environ.get("SANDBOX_RUN_TIMEOUT_SECONDS", "240"))
QUEUE_WAIT_SECONDS = 300
WORK_ROOT = Path(os.environ.get("SANDBOX_WORK_DIR", tempfile.gettempdir()))
# Between runs, kill every leftover process of this user and empty /tmp and the work folder. Only inside the sandbox
# image, where this user runs nothing else: the image sets SANDBOX_CLEANUP=1, a developer machine never does.
CLEANUP = os.environ.get("SANDBOX_CLEANUP") == "1" and os.name == "posix"
TMP_ROOT = Path("/tmp")
SHM_ROOT = Path("/dev/shm")
MQUEUE_ROOT = Path("/dev/mqueue")

_TARGET = re.compile(r"^(?!/)(?!.*\.\.)(?!-)[A-Za-z0-9_./ -]*$")
DEFAULT_CONCURRENT = 1  # runs share one user and network namespace; raising this is the operator's choice (docs/sandbox.md)
MAX_CONCURRENT = 8


def max_concurrent(env: Mapping[str, str]) -> int:
    """SANDBOX_MAX_CONCURRENT: how many runs may execute at once (1 to 8). Anything else falls back to 1."""
    raw = env.get("SANDBOX_MAX_CONCURRENT")
    if raw is None or raw.strip() == "":
        return DEFAULT_CONCURRENT
    try:
        value = int(raw)
    except ValueError:
        value = 0
    if not 1 <= value <= MAX_CONCURRENT:
        print(f"SANDBOX_MAX_CONCURRENT={raw[:20]!r} is not a whole number from 1 to {MAX_CONCURRENT}; using {DEFAULT_CONCURRENT}.",
              flush=True)
        return DEFAULT_CONCURRENT
    return value


_LOCK = threading.BoundedSemaphore(max_concurrent(os.environ))

# NuGet sources are cleared so restore can only use packages already in the image.
NUGET_CONFIG = """<?xml version="1.0" encoding="utf-8"?>
<configuration>
  <packageSources><clear /></packageSources>
</configuration>
"""


@dataclass
class Context:
    """One run's working state. Each run has its own directory, home and environment; nothing is shared."""

    workdir: Path
    target: str
    home: Path
    env: dict[str, str]
    deadline: float

    @property
    def project(self) -> Path:
        return self.workdir / self.target if self.target else self.workdir

    def remaining(self) -> float:
        return max(1.0, self.deadline - time.monotonic())


@dataclass(frozen=True)
class Runner:
    """An allowlisted runner: an optional offline dependency step, a fixed command and a result parser."""

    id: str
    argv: Callable[[Context], list[str]]
    parse: Callable[[str], parsers.Parsed]
    limitation: str
    language: str
    tools: tuple[str, ...]  # every program it needs; without them (the light image) the run is refused (docs/sandbox.md)
    prepare: Callable[[Context], list[str]] | None = None
    in_project: bool = False  # run in the target directory instead of the repository root


def _prepare_dotnet(ctx: Context) -> list[str]:
    (ctx.workdir / "NuGet.Config").write_text(NUGET_CONFIG, encoding="utf-8")
    return []


PIP_RESERVE_SECONDS = 60  # stop retrying single packages once less than this is left for the tests


def _prepare_pytest(ctx: Context) -> list[str]:
    """Install the repository's Python dependencies from the offline wheelhouse into the run's home."""
    notes: list[str] = []
    paths = [str(ctx.workdir), str(ctx.workdir / "src")]
    wheelhouse = Path(os.environ.get("SANDBOX_WHEELHOUSE", "/opt/wheels"))
    specs = deps.python_specs(ctx.workdir, ctx.target, notes)
    if specs and wheelhouse.is_dir():
        site = ctx.home / "site"
        env = {**ctx.env, "PIP_BREAK_SYSTEM_PACKAGES": "1", "PIP_NO_CACHE_DIR": "1"}

        def pip(batch: list[str]) -> bool:
            if ctx.deadline - time.monotonic() < PIP_RESERVE_SECONDS:
                return False
            code, _, _ = run_process(
                [sys.executable, "-m", "pip", "install", "--no-index", "--only-binary=:all:", "--find-links", str(wheelhouse),
                 "--target", str(site), "--disable-pip-version-check", "--no-input", "--no-warn-script-location",
                 "--quiet", *batch], ctx.workdir, env, max(1.0, ctx.deadline - time.monotonic() - PIP_RESERVE_SECONDS))
            return code == 0

        notes += deps.install_python(specs, pip)
        paths.insert(0, str(site))
    ctx.env["PYTHONPATH"] = os.pathsep.join(paths)
    return notes


# ---- Node, Go and Java ----------------------------------------------------------------------------------------

INSTALL_RESERVE_SECONDS = 90  # time kept back for the tests when a dependency install runs long
NODE_LOCKS = ("yarn.lock", "pnpm-lock.yaml", "bun.lock", "bun.lockb")


def _opt(name: str, default: str) -> Path:
    return Path(os.environ.get(name, default))


_NPM_MISSING = re.compile(r"registry\.npmjs\.org/(@?[A-Za-z0-9._~-]+(?:%2[fF][A-Za-z0-9._~-]+)?)")


def _npm_missing(output: str) -> list[str]:
    found = (m.replace("%2f", "/").replace("%2F", "/") for m in _NPM_MISSING.findall(output[-200_000:]))
    return list(dict.fromkeys(found))[:20]


def _first_error(output: str) -> str:
    for line in output.splitlines():
        text = line.strip()
        if text.lower().startswith(("npm error", "npm err!")) and "complete log" not in text and len(text) > 10:
            return text[:300]
    lines = [line.strip() for line in output.splitlines() if line.strip()]
    return lines[-1][:300] if lines else "no output"


def _run_npm_cache(ctx: Context) -> Path:
    """An npm cache of the run's own. npm finds nothing in a cache it cannot write to, and the image's cache is
    read-only so that runs cannot change what later runs install. The index (about 5 MB) is copied; the package
    contents (about 300 MB) are linked and stay read-only."""
    shared = _opt("SANDBOX_NPM_CACHE", "/opt/npm-cache") / "_cacache"
    own = ctx.home / "npm-cache"
    if (shared / "index-v5").is_dir() and not own.exists():
        (own / "_cacache").mkdir(parents=True)
        shutil.copytree(shared / "index-v5", own / "_cacache" / "index-v5")
        (own / "_cacache" / "content-v2").symlink_to(shared / "content-v2", target_is_directory=True)
    return own


def _prepare_node(ctx: Context) -> list[str]:
    """Install the project's packages from the offline npm cache; without them, fall back to the sandbox's test tools."""
    project = ctx.project
    if (project / "node_modules").is_dir():
        return ["The node_modules folder committed to the repository was used as is."]
    notes: list[str] = []
    lock = project / "package-lock.json"
    others = [name for name in NODE_LOCKS if (project / name).is_file()]
    if others and not lock.is_file():
        notes.append(f"The repository uses {others[0]}; npm installed from package.json without it, so package versions may differ.")
    env = {**ctx.env, "npm_config_cache": str(_run_npm_cache(ctx)),
           "npm_config_logs_dir": str(ctx.home / "npm-logs"), "npm_config_update_notifier": "false"}
    argv = (["npm", "ci"] if lock.is_file() else ["npm", "install", "--no-package-lock"]) + [
        "--offline", "--ignore-scripts", "--no-audit", "--no-fund"]
    code, _, output = run_process(argv, project, env, max(1.0, ctx.remaining() - INSTALL_RESERVE_SECONDS))
    if code == 0:
        return [*notes, "Node packages came from the sandbox's offline npm cache; package install scripts were not run."]
    shutil.rmtree(project / "node_modules", ignore_errors=True)
    ctx.env["NODE_PATH"] = str(_opt("SANDBOX_NODE_TOOLS", "/opt/node-tools") / "node_modules")
    missing = _npm_missing(output)
    reason = f"not in the offline npm cache: {', '.join(missing)}" if missing else _first_error(output)
    return [*notes, f"The repository's Node packages could not be installed offline ({reason}). The tests ran with "
                    "the sandbox's own test tools only, so tests that import other packages fail."]


def _node_bin(ctx: Context, name: str) -> str:
    for candidate in (ctx.project / "node_modules" / ".bin" / name,
                      _opt("SANDBOX_NODE_TOOLS", "/opt/node-tools") / "node_modules" / ".bin" / name):
        if candidate.exists():
            return str(candidate)
    return name


def _prepare_go(ctx: Context) -> list[str]:
    vendored = (ctx.project / "vendor" / "modules.txt").is_file()
    if not (ctx.project / "go.work").is_file():  # workspace mode refuses -mod
        ctx.env["GOFLAGS"] = "-mod=vendor" if vendored else "-mod=mod"
    ctx.env.update({
        "GOPROXY": "off", "GOSUMDB": "off", "GOTOOLCHAIN": "local", "GOTELEMETRY": "off",
        "GOMODCACHE": str(_opt("SANDBOX_GOMODCACHE", "/opt/gomod")), "GOCACHE": str(ctx.home / "gocache"),
        "GOPATH": str(ctx.home / "go"), "CGO_ENABLED": "0",
    })
    return ["The repository's vendor folder was used for Go modules."] if vendored else []


def _wrapper_note(ctx: Context, name: str, tool: str) -> list[str]:
    if (ctx.project / name).is_file():
        return [f"The repository's {name} was not run, because it downloads {tool}; the sandbox's own {tool} was used, so the "
                "version may differ."]
    return []


def _prepare_maven(ctx: Context) -> list[str]:
    ctx.env["MAVEN_OPTS"] = "-Xmx768m"
    ctx.env["JAVA_TOOL_OPTIONS"] = f"-Djava.io.tmpdir={ctx.home / 'tmp'}"  # forked test JVMs too; /tmp is shared
    return _wrapper_note(ctx, "mvnw", "Maven")


def _maven_argv(ctx: Context) -> list[str]:
    argv = ["mvn", "-o", "-B", "-fae", "-Dstyle.color=never", "-DtrimStackTrace=true", f"-Dmaven.repo.local={ctx.home / 'm2'}"]
    tail = _opt("SANDBOX_MAVEN_REPO", "/opt/m2")
    if tail.is_dir():
        argv.append(f"-Dmaven.repo.local.tail={tail}")
    return [*argv, "test"]


def _prepare_gradle(ctx: Context) -> list[str]:
    ctx.env.update({"GRADLE_USER_HOME": str(ctx.home / "gradle"), "GRADLE_RO_DEP_CACHE": str(_opt("SANDBOX_GRADLE_RO_CACHE", "/opt/gradle-ro")),
                    "GRADLE_OPTS": "-Xmx384m", "JAVA_TOOL_OPTIONS": f"-Djava.io.tmpdir={ctx.home / 'tmp'}"})
    return _wrapper_note(ctx, "gradlew", "Gradle")


def _gradle_argv(ctx: Context) -> list[str]:
    argv = ["gradle", "test", "--offline", "--no-daemon", "--continue", "--console=plain", "-Dorg.gradle.jvmargs=-Xmx768m"]
    init = _opt("SANDBOX_GRADLE_INIT", "/opt/hauntops/init.gradle")
    return [*argv, "-I", str(init)] if init.is_file() else argv


NODE_LIMITATION = ("Node packages come only from the sandbox's offline npm cache (docs/sandbox.md); the sandbox has no network.")
NODE_TOOLS = ("node", "npm")


RUNNERS: dict[str, Runner] = {
    "dotnet-test": Runner(
        id="dotnet-test",
        argv=lambda ctx: ["dotnet", "test", *([ctx.target] if ctx.target else []), "--nologo",
                          "--logger", "console;verbosity=normal", "-p:TreatWarningsAsErrors=false"],
        parse=parsers.dotnet, prepare=_prepare_dotnet, language=".NET", tools=("dotnet",),
        limitation="Only packages pre-restored in the sandbox image are available; the sandbox has no network.",
    ),
    "pytest": Runner(
        id="pytest",
        argv=lambda ctx: [sys.executable, "-m", "pytest", "-q", "-rf", "-p", "no:cacheprovider", *([ctx.target] if ctx.target else [])],
        parse=parsers.pytest, prepare=_prepare_pytest, language="Python", tools=(),  # this server runs on the same Python
        limitation="Python packages come only from the sandbox's offline package set (docs/sandbox.md); the sandbox has no network.",
    ),
    "jest": Runner(id="jest", argv=lambda ctx: [_node_bin(ctx, "jest"), "--ci", "--watchAll=false"], parse=parsers.jest,
                   prepare=_prepare_node, in_project=True, language="Node", tools=NODE_TOOLS, limitation=NODE_LIMITATION),
    "vitest": Runner(id="vitest", argv=lambda ctx: [_node_bin(ctx, "vitest"), "run"], parse=parsers.vitest,
                     prepare=_prepare_node, in_project=True, language="Node", tools=NODE_TOOLS, limitation=NODE_LIMITATION),
    "mocha": Runner(id="mocha", argv=lambda ctx: [_node_bin(ctx, "mocha")], parse=parsers.mocha,
                    prepare=_prepare_node, in_project=True, language="Node", tools=NODE_TOOLS, limitation=NODE_LIMITATION),
    "go-test": Runner(
        id="go-test", argv=lambda ctx: ["go", "test", "-v", "-count=1", "./..."], parse=parsers.go, prepare=_prepare_go,
        in_project=True, language="Go", tools=("go",),
        limitation="Go modules come only from the repository's vendor folder or the sandbox's offline module cache; the sandbox has no network.",
    ),
    "maven-test": Runner(
        id="maven-test", argv=_maven_argv, parse=parsers.maven, prepare=_prepare_maven, in_project=True, language="Java", tools=("java", "mvn"),
        limitation="Maven runs offline: artifacts come only from the sandbox's pre-filled repository; the sandbox has no network.",
    ),
    "gradle-test": Runner(
        id="gradle-test", argv=_gradle_argv, parse=parsers.gradle, prepare=_prepare_gradle, in_project=True, language="Java", tools=("java", "gradle"),
        limitation="Gradle runs offline: dependencies come only from the sandbox's pre-filled cache; the sandbox has no network.",
    ),
}


def missing_tool(runner: Runner) -> str | None:
    """Why this image cannot run the runner's tests, or None when everything it needs is installed."""
    if all(shutil.which(tool) for tool in runner.tools):
        return None
    return (f"This sandbox has no {runner.language}. Tests for {runner.language} projects need the full sandbox: "
            "see docs/sandbox.md.")


def available_runners() -> list[str]:
    return sorted(runner.id for runner in RUNNERS.values() if missing_tool(runner) is None)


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


def parse_counts(runner: str, output: str) -> tuple[dict[str, int] | None, list[str]]:
    counts, failed, _ = RUNNERS[runner].parse(output)
    return counts, failed


def classify(exit_code: int | None, timed_out: bool, tests: dict[str, int] | None) -> str:
    if timed_out:
        return "timed_out"
    if tests is None:  # no summary (or no tests ran): never a pass, whatever the exit code
        return "error"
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


def run_process(argv: list[str], cwd: Path, env: dict[str, str], timeout: float) -> tuple[int | None, bool, str]:
    """Run one process in its own process group. Returns (exit code or None on timeout, timed out, output)."""
    try:
        proc = subprocess.Popen(argv, cwd=cwd, env=env, stdin=subprocess.DEVNULL, stdout=subprocess.PIPE,
                                stderr=subprocess.STDOUT, preexec_fn=_limits if os.name == "posix" else None)  # noqa: PLW1509
    except OSError as ex:  # the tool is not installed in this image
        return 127, False, f"{argv[0]} could not be started ({type(ex).__name__})."
    head = bytearray()
    tail = bytearray()
    head_limit = MAX_OUTPUT_BYTES * 3 // 4  # result summaries come at the end: keep the start and a rolling end
    tail_limit = MAX_OUTPUT_BYTES - head_limit
    size = 0

    def pump() -> None:
        nonlocal size, tail
        assert proc.stdout is not None
        for block in iter(lambda: proc.stdout.read1(65536), b""):  # type: ignore[union-attr]
            size += len(block)
            room = head_limit - len(head)
            if room > 0:
                head.extend(block[:room])
                block = block[room:]
            if block:
                tail.extend(block)
                if len(tail) > tail_limit * 2:
                    tail = tail[-tail_limit:]

    reader = threading.Thread(target=pump, daemon=True)
    reader.start()
    timed_out = False
    try:
        proc.wait(timeout=timeout)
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
    if size > MAX_OUTPUT_BYTES:
        kept = bytes(tail[-tail_limit:])
        output = (bytes(head).decode("utf-8", "replace")
                  + f"\n[output truncated: {size - len(head) - len(kept)} bytes left out of the middle]\n"
                  + kept.decode("utf-8", "replace"))
    else:
        output = (bytes(head) + bytes(tail)).decode("utf-8", "replace")
    return (None if timed_out else proc.returncode), timed_out, output


def base_env(home: Path) -> dict[str, str]:
    return {
        "PATH": os.environ.get("PATH", "/usr/local/bin:/usr/bin:/bin"), "HOME": str(home), "DOTNET_CLI_HOME": str(home),
        "DOTNET_NOLOGO": "1", "DOTNET_CLI_TELEMETRY_OPTOUT": "1", "DOTNET_SKIP_FIRST_TIME_EXPERIENCE": "1",
        "DOTNET_ROLL_FORWARD": "Major",  # net8.0 and net9.0 tests run on the image's only runtime, .NET 10
        "NUGET_PACKAGES": os.environ.get("NUGET_PACKAGES", str(home / "nuget")), "PYTHONDONTWRITEBYTECODE": "1",
        "LANG": "C.UTF-8", "CI": "true", "NO_COLOR": "1", "FORCE_COLOR": "0", "TMPDIR": str(home / "tmp"),
        # No long-lived build servers: every process of a run must end with the run.
        "MSBUILDDISABLENODEREUSE": "1", "DOTNET_CLI_USE_MSBUILD_SERVER": "0", "UseSharedCompilation": "false",
        **({"SYSTEMROOT": os.environ["SYSTEMROOT"]} if "SYSTEMROOT" in os.environ else {}),  # Windows hosts (tests)
    }


def execute(runner: Runner, ctx: Context) -> tuple[int | None, bool, str, list[str]]:
    """Prepare dependencies, then run the tests. Returns (exit code, timed out, output, limitations)."""
    limitations = runner.prepare(ctx) if runner.prepare else []
    if time.monotonic() >= ctx.deadline:
        return None, True, "", limitations
    cwd = ctx.project if runner.in_project else ctx.workdir
    exit_code, timed_out, output = run_process(runner.argv(ctx), cwd, ctx.env, ctx.remaining())
    return exit_code, timed_out, output, limitations


_ACTIVE = 0
_ACTIVE_LOCK = threading.Lock()


def _protected_pids() -> set[int]:
    """This server and its parents (in the image the server is process 1; a wrapper shell would be its parent)."""
    pids, pid = set(), os.getpid()
    while pid > 0 and pid not in pids:
        pids.add(pid)
        try:
            stat = Path(f"/proc/{pid}/stat").read_text()
            pid = int(stat.rsplit(")", 1)[1].split()[1])
        except (OSError, ValueError, IndexError):
            break
    return pids


def _leftover_pids() -> list[int]:
    uid, keep, found = os.getuid(), _protected_pids(), []
    for entry in Path("/proc").iterdir():
        if not entry.name.isdigit() or int(entry.name) in keep:
            continue
        try:
            status = (entry / "status").read_text()
        except OSError:
            continue
        uid_line = next((line for line in status.splitlines() if line.startswith("Uid:")), "")
        if uid_line.split()[1:2] == [str(uid)] and "\nState:\tZ" not in status:
            found.append(int(entry.name))
    return found


def sweep() -> None:
    """
    Removes everything a finished run left behind, so nothing reaches another project's run: processes that escaped
    the run's process group (for example with setsid), files in /tmp, and stray work folders. Runs only when no run is
    active, and only with SANDBOX_CLEANUP=1 (the sandbox image), where this user runs nothing but the server.
    """
    if not CLEANUP:
        return
    if os.getpid() == 1:
        # As process 1 (the image), kill(-1) signals every process this user may signal, whether or not a /proc listing
        # shows it (listings miss processes while a fork chain churns). Repeated, a process forked during one pass is
        # caught by the next; reaping in between frees the pids the zombies hold.
        for _ in range(10):
            try:
                os.kill(-1, signal.SIGKILL)
            except (ProcessLookupError, PermissionError):
                pass
            _reap()
            time.sleep(0.01)
    deadline = time.monotonic() + 5
    quiet = 0
    # A process forked at the moment of a kill or a /proc listing can be missed by it, so the user counts as clean only
    # after several listings in a row find nothing.
    while quiet < 5 and time.monotonic() < deadline:
        leftover = _leftover_pids()
        if not leftover:
            quiet += 1
            time.sleep(0.02)
            continue
        quiet = 0
        if os.getpid() == 1:
            # As process 1 (the image), one kill(-1) signals every process this user may signal at once, so a fork
            # chain cannot slip between reading /proc and killing. The kernel never signals process 1 this way.
            try:
                os.kill(-1, signal.SIGKILL)
            except (ProcessLookupError, PermissionError):
                pass
        else:
            for pid in leftover:
                try:
                    os.kill(pid, signal.SIGKILL)
                except (ProcessLookupError, PermissionError):
                    pass
        _reap()
        time.sleep(0.02)
    if _leftover_pids():
        print("Sandbox cleanup: some processes from a finished run could not be stopped.", flush=True)
    _reap()
    keep = os.environ.get("SANDBOX_SWEEP_KEEP", "")  # only the test suite sets this, for pytest's own folder
    for root in (TMP_ROOT, WORK_ROOT, SHM_ROOT, MQUEUE_ROOT):
        try:
            entries = list(root.iterdir())
        except OSError:
            continue
        for entry in entries:
            if keep and str(entry) == keep:
                continue
            try:
                if entry.is_dir() and not entry.is_symlink():
                    shutil.rmtree(entry, ignore_errors=True)
                else:
                    entry.unlink(missing_ok=True)
            except OSError:
                pass


def _reap() -> None:
    """Orphans are re-parented to this server (process 1 in the image): collect the ones that have exited."""
    while True:
        try:
            pid, _ = os.waitpid(-1, os.WNOHANG)
        except ChildProcessError:
            return
        if pid == 0:
            return


def _begin_run() -> None:
    global _ACTIVE
    with _ACTIVE_LOCK:
        if _ACTIVE == 0:
            sweep()
        _ACTIVE += 1


def _end_run() -> None:
    global _ACTIVE
    with _ACTIVE_LOCK:
        _ACTIVE -= 1
        if _ACTIVE == 0:
            sweep()


def run(body: dict[str, Any]) -> dict[str, Any]:
    started = time.monotonic()
    run_id = str(body.get("runId", "")) if isinstance(body, dict) else ""
    try:
        run_id, runner_id, target, archive = validate(body)
        if (missing := missing_tool(RUNNERS[runner_id])) is not None:
            raise Rejected(missing)
    except Rejected as ex:
        return result(run_id or "00000000-0000-0000-0000-000000000000", "rejected", None, started, None, [], "", [str(ex)])
    if not _LOCK.acquire(timeout=QUEUE_WAIT_SECONDS):
        return result(run_id, "rejected", None, started, None, [], "", ["The sandbox is busy with other runs."])
    began = False
    workdir: Path | None = None
    try:
        _begin_run()
        began = True
        workdir = Path(tempfile.mkdtemp(prefix=f"run-{run_id}-", dir=WORK_ROOT))
        try:
            extract(archive, workdir)
        except Rejected as ex:
            return result(run_id, "rejected", None, started, None, [], "", [str(ex)])
        # validate() refuses "..", and extract() refuses links; this holds even if one of them misses a case.
        # The text is compared before the disk is read; the second check follows links.
        root = os.path.realpath(workdir)
        inside = os.path.normpath(os.path.join(root, target))
        if not inside.startswith(root) or not Path(inside).resolve().is_relative_to(root):
            return result(run_id, "rejected", None, started, None, [], "", [f"Target {target!r} is outside the repository."])
        target_path = Path(inside)
        if target and not target_path.exists():
            return result(run_id, "rejected", None, started, None, [], "", [f"Target {target!r} does not exist at this commit."])
        runner = RUNNERS[runner_id]
        if target and runner.in_project and not target_path.is_dir():
            return result(run_id, "rejected", None, started, None, [], "", [f"Target {target!r} must be a folder for {runner_id}."])
        home = workdir / ".sandbox-home"
        (home / "tmp").mkdir(parents=True, exist_ok=True)
        # The time limit starts once the run has a slot and its files, not while it waits in the queue.
        ctx = Context(workdir=workdir, target=target, home=home, env=base_env(home), deadline=time.monotonic() + RUN_TIMEOUT_SECONDS)
        exit_code, timed_out, output, prepared = execute(runner, ctx)
        tests, failed, notes = runner.parse(output)
        limitations = [runner.limitation, *prepared, *notes]
        if timed_out:
            limitations.append(f"The run was stopped after {RUN_TIMEOUT_SECONDS} seconds.")
        if tests is None and not timed_out:
            limitations.append(f"The test tool exited with code {exit_code} without printing a result summary; see the output tail.")
        return result(run_id, classify(exit_code, timed_out, tests), exit_code, started, tests, failed, output, limitations)
    finally:
        if workdir is not None:
            shutil.rmtree(workdir, ignore_errors=True)
        if began:
            _end_run()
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
            self._send(200, {"status": "ok", "runners": available_runners()})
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


def _not_dumpable() -> None:
    """Tests run as this server's user: without this, a test could attach to the server (ptrace) and outlive cleanup."""
    if sys.platform != "linux":
        return
    try:
        import ctypes

        ctypes.CDLL(None, use_errno=True).prctl(4, 0, 0, 0, 0)  # PR_SET_DUMPABLE = 4
    except (OSError, AttributeError):
        print("Could not mark the sandbox server as not dumpable.", flush=True)


def main() -> None:
    _not_dumpable()
    WORK_ROOT.mkdir(parents=True, exist_ok=True)
    port = int(os.environ.get("SANDBOX_PORT", "8090"))
    print(f"HauntOps sandbox listening on :{port}; runners: {', '.join(available_runners())}", flush=True)
    ThreadingHTTPServer(("0.0.0.0", port), Handler).serve_forever()  # noqa: S104 - internal network only


if __name__ == "__main__":
    main()
