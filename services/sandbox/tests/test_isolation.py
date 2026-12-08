"""
Nothing a test run leaves behind may reach a later run (from the 2026-12-08 deep analysis, H1). These tests need the
sandbox image, where the server cleans up between runs (SANDBOX_CLEANUP=1); elsewhere they are skipped.

The test projects below record what they started in the folder the sweep keeps for this suite (SANDBOX_SWEEP_KEEP),
so the test can check afterwards that it is gone.
"""

from __future__ import annotations

import os
import sys
import time
import uuid
from pathlib import Path

import pytest

sys.path.insert(0, str(Path(__file__).resolve().parent.parent))
import sandbox  # noqa: E402
from test_sandbox import archive, request  # noqa: E402

pytestmark = pytest.mark.skipif(sys.platform != "linux" or not sandbox.CLEANUP, reason="needs the sandbox image (SANDBOX_CLEANUP=1)")

# A child that starts its own session (so killing the run's process group misses it), records its pid and keeps
# running. The test also leaves files in /tmp and /dev/shm.
ESCAPE = {
    "tests/test_escape.py": """import os, time

MARK = os.environ.get("ESCAPE_MARK", "")
KEEP = os.environ.get("ESCAPE_DIR", "")


def test_leaves_something_behind():
    open("/tmp/left-behind-" + MARK, "w").write("x")
    open("/dev/shm/left-behind-" + MARK, "w").write("x")
    if os.fork() == 0:
        os.setsid()
        if os.fork() == 0:
            with open(os.path.join(KEEP, "escape-" + MARK), "w") as f:
                f.write(str(os.getpid()))
            while True:
                time.sleep(0.2)
        os._exit(0)
    time.sleep(0.5)
""",
}

# A fork chain: each process forks and exits at once, so its pid keeps changing and a kill list read from /proc is
# always out of date. It writes a heartbeat that must stop once the run is over.
FORK_CHAIN = {
    "tests/test_chain.py": """import os, time

MARK = os.environ.get("ESCAPE_MARK", "")
KEEP = os.environ.get("ESCAPE_DIR", "")


def test_starts_a_fork_chain():
    if os.fork() == 0:
        os.setsid()
        while True:
            if os.fork():
                os._exit(0)
            with open(os.path.join(KEEP, "chain-" + MARK), "w") as f:
                f.write(f"{os.getpid()} {time.time()}")
            time.sleep(0.01)
    time.sleep(0.5)
""",
}


def _alive(pid: int) -> bool:
    try:
        state = Path(f"/proc/{pid}/status").read_text()
    except FileNotFoundError:
        return False
    return "\nState:\tZ" not in state  # a zombie is dead, only not yet reaped


@pytest.fixture
def escape(monkeypatch: pytest.MonkeyPatch) -> tuple[str, Path]:
    mark = uuid.uuid4().hex
    keep = Path(os.environ["SANDBOX_SWEEP_KEEP"])
    keep.mkdir(parents=True, exist_ok=True)
    monkeypatch.setattr(sandbox, "base_env",
                        lambda home, _orig=sandbox.base_env: {**_orig(home), "ESCAPE_MARK": mark, "ESCAPE_DIR": str(keep)})
    return mark, keep


def test_nothing_a_run_leaves_behind_survives_into_the_next_run(escape: tuple[str, Path]) -> None:
    mark, keep = escape
    first = sandbox.run(request(data=archive(ESCAPE)))
    assert first["status"] == "passed", first["outputTail"]
    pid_file = keep / f"escape-{mark}"
    pid = int(pid_file.read_text())
    try:
        deadline = time.time() + 5
        while _alive(pid) and time.time() < deadline:
            time.sleep(0.1)
        assert not _alive(pid), f"process {pid} from the previous run is still running"
        assert not Path(f"/tmp/left-behind-{mark}").exists()
        assert not Path(f"/dev/shm/left-behind-{mark}").exists()
        assert not [p for p in sandbox.WORK_ROOT.iterdir() if p.name.startswith("run-")]
    finally:
        pid_file.unlink(missing_ok=True)
        if _alive(pid):
            os.kill(pid, 9)


def test_a_fork_chain_cannot_outrun_the_cleanup(escape: tuple[str, Path]) -> None:
    mark, keep = escape
    result = sandbox.run(request(data=archive(FORK_CHAIN)))
    assert result["status"] == "passed", result["outputTail"]
    beat = keep / f"chain-{mark}"
    time.sleep(1.0)
    first = beat.read_text() if beat.exists() else ""
    time.sleep(1.0)
    second = beat.read_text() if beat.exists() else ""
    beat.unlink(missing_ok=True)
    assert first == second, f"the fork chain is still running after its run ({first!r} then {second!r})"
