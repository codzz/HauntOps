"""The cleanup between runs must not fail a run when the system refuses a signal."""

from __future__ import annotations

import os
import signal
import sys
from pathlib import Path

import pytest

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import sandbox  # noqa: E402


def test_the_sweep_finishes_when_the_system_refuses_to_signal(monkeypatch: pytest.MonkeyPatch,
                                                          tmp_path: Path) -> None:
    """As process 1, kill(-1) raises PermissionError when the processes left are ones this user may not signal."""
    signalled: list[int] = []

    def refuse(pid: int, sig: int) -> None:
        signalled.append(pid)
        raise PermissionError(1, "Operation not permitted")

    # The sweep empties these folders. Point every one of them inside this test, never at the machine's own.
    for name in ("TMP_ROOT", "WORK_ROOT", "SHM_ROOT", "MQUEUE_ROOT"):
        root = tmp_path / name
        root.mkdir()
        (root / "left-behind").write_text("x", encoding="utf-8")
        monkeypatch.setattr(sandbox, name, root)

    leftovers = [[4242]]
    monkeypatch.setattr(sandbox, "CLEANUP", True)
    monkeypatch.setattr(signal, "SIGKILL", 9, raising=False)  # not defined on Windows
    monkeypatch.setattr(os, "getpid", lambda: 1)
    monkeypatch.setattr(os, "kill", refuse)
    monkeypatch.setattr(sandbox, "_reap", lambda: None)
    monkeypatch.setattr(sandbox, "_leftover_pids", lambda: leftovers.pop() if leftovers else [])

    sandbox.sweep()

    assert signalled and set(signalled) == {-1}
    assert not list(tmp_path.glob("*/left-behind"))
