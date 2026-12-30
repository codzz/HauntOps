"""Which tests need a sandbox image. The image says what it is (SANDBOX_IMAGE, set in the Dockerfile): the full one must
run every test, so a toolchain missing from it fails the suite; the light one skips only what it leaves out on purpose."""

from __future__ import annotations

import os
from pathlib import Path

import pytest

IMAGE = os.environ.get("SANDBOX_IMAGE", "")
RUNNERS_OF = {
    "full": ["dotnet-test", "go-test", "gradle-test", "jest", "maven-test", "mocha", "pytest", "vitest"],
    "light": ["dotnet-test", "pytest"],
}
_IN_LIGHT = (".NET", "Python")


def in_image(toolchain: str, *paths: str) -> pytest.MarkDecorator:
    """Skips a test outside the image, and in the light image when it has no such toolchain. Never skips in the full one."""
    if IMAGE == "light" and toolchain not in _IN_LIGHT:
        return pytest.mark.skipif(True, reason=f"the light sandbox has no {toolchain}")
    outside = IMAGE not in RUNNERS_OF and not all(Path(p).exists() for p in paths)
    return pytest.mark.skipif(outside, reason="needs the sandbox image's toolchains and caches")
