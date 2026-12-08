"""Test setup for the sandbox suite."""

from __future__ import annotations

import os
import sys

import pytest


def pytest_configure(config: pytest.Config) -> None:
    # In the sandbox image the server empties /tmp between runs (SANDBOX_CLEANUP=1), so pytest keeps its own temporary
    # folders in /dev/shm, which the sandbox does not clean.
    if sys.platform == "linux" and os.environ.get("SANDBOX_CLEANUP") == "1" and config.option.basetemp is None:
        config.option.basetemp = "/dev/shm/pytest-sandbox"
        # The sweep empties /dev/shm too; this one folder (pytest's, and the escape tests' records) is kept.
        os.environ["SANDBOX_SWEEP_KEEP"] = "/dev/shm/pytest-sandbox"
