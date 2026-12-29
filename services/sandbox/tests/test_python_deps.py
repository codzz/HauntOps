"""Python test dependencies: which specs are collected, and how a partial offline install is reported."""

from __future__ import annotations

import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import deps  # noqa: E402

PYPROJECT = """
[project]
name = "shop"
dependencies = ["pydantic>=2", "requests>=2"]

[project.optional-dependencies]
test = ["freezegun"]
docs = ["sphinx"]

[dependency-groups]
dev = ["pytest-mock", {include-group = "lint"}]
lint = ["ruff"]
"""


def test_specs_come_from_requirements_files_and_test_groups_of_pyproject(tmp_path: Path) -> None:
    (tmp_path / "requirements.txt").write_text("requests==2.20.0\n# a comment\n\n-e .\n--index-url https://x\nflask>=2 ; python_version > '3.8'\n")
    (tmp_path / "pyproject.toml").write_text(PYPROJECT)
    assert deps.python_specs(tmp_path, "") == [
        "requests==2.20.0", "flask>=2 ; python_version > '3.8'", "pydantic>=2", "freezegun", "pytest-mock",
    ]


def test_specs_in_the_target_directory_are_read_too(tmp_path: Path) -> None:
    (tmp_path / "svc").mkdir()
    (tmp_path / "svc" / "requirements-dev.txt").write_text("httpx\n")
    (tmp_path / "requirements.txt").write_text("attrs\n")
    assert deps.python_specs(tmp_path, "svc") == ["attrs", "httpx"]
    assert deps.python_specs(tmp_path, "svc/tests/test_x.py") == ["attrs"]


def test_a_broken_pyproject_is_reported_not_fatal(tmp_path: Path) -> None:
    (tmp_path / "pyproject.toml").write_text("[project\n")
    notes: list[str] = []
    assert deps.python_specs(tmp_path, "", notes) == []
    assert "pyproject.toml" in notes[0]


class FakePip:
    def __init__(self, available: set[str]) -> None:
        self.available = available
        self.calls: list[list[str]] = []

    def __call__(self, specs: list[str]) -> bool:
        self.calls.append(specs)
        return all(s in self.available for s in specs)


def test_everything_installs_in_one_step() -> None:
    pip = FakePip({"attrs", "httpx"})
    assert deps.install_python(["attrs", "httpx"], pip) == []
    assert pip.calls == [["attrs", "httpx"]]


def test_a_missing_pin_falls_back_to_the_offline_version_and_a_missing_package_is_named() -> None:
    pip = FakePip({"attrs", "requests"})
    notes = deps.install_python(["attrs", "requests==2.20.0", "leftpad>=1"], pip)
    assert pip.calls[0] == ["attrs", "requests==2.20.0", "leftpad>=1"]
    assert ["requests"] in pip.calls
    assert len(notes) == 1
    assert "2 of 3" in notes[0]
    assert "requests (pinned ==2.20.0)" in notes[0]
    assert "not available offline: leftpad" in notes[0]


def test_no_specs_means_no_install() -> None:
    pip = FakePip(set())
    assert deps.install_python([], pip) == []
    assert pip.calls == []


def _wheel(directory: Path, name: str, version: str, code: str) -> None:
    """A minimal pure-Python wheel, built by hand so the test needs no network."""
    import base64
    import hashlib
    import zipfile

    dist = f"{name}-{version}.dist-info"
    files = {f"{name}/__init__.py": code,
             f"{dist}/METADATA": f"Metadata-Version: 2.1\nName: {name}\nVersion: {version}\n",
             f"{dist}/WHEEL": "Wheel-Version: 1.0\nGenerator: test\nRoot-Is-Purelib: true\nTag: py3-none-any\n"}
    record = []
    for path, text in files.items():
        digest = base64.urlsafe_b64encode(hashlib.sha256(text.encode()).digest()).rstrip(b"=").decode()
        record.append(f"{path},sha256={digest},{len(text.encode())}")
    record.append(f"{dist}/RECORD,,")
    with zipfile.ZipFile(directory / f"{name}-{version}-py3-none-any.whl", "w") as zf:
        for path, text in files.items():
            zf.writestr(path, text)
        zf.writestr(f"{dist}/RECORD", "\n".join(record) + "\n")


def _has_pip() -> bool:
    import importlib.util

    return importlib.util.find_spec("pip") is not None


import pytest  # noqa: E402


def _run_pytest(files: dict[str, str]) -> dict[str, object]:
    import base64
    import io
    import tarfile
    import uuid

    import sandbox

    buf = io.BytesIO()
    with tarfile.open(fileobj=buf, mode="w:gz") as tar:
        for name, text in files.items():
            info = tarfile.TarInfo(name)
            info.size = len(text.encode())
            tar.addfile(info, io.BytesIO(text.encode()))
    return sandbox.run({"schemaVersion": 1, "runId": str(uuid.uuid4()), "runner": "pytest", "target": "",
                        "archive": base64.b64encode(buf.getvalue()).decode()})


@pytest.mark.skipif(not _has_pip(), reason="pip is not installed in this Python (it is in the sandbox image)")
def test_a_real_run_installs_dependencies_from_the_wheelhouse(tmp_path: Path, monkeypatch: pytest.MonkeyPatch) -> None:
    wheelhouse = tmp_path / "wheels"
    wheelhouse.mkdir()
    _wheel(wheelhouse, "tinylib", "1.0", "def double(x):\n    return 2 * x\n")
    monkeypatch.setenv("SANDBOX_WHEELHOUSE", str(wheelhouse))
    files = {"requirements.txt": "tinylib==0.9\nleftpad\n",
             "tests/test_lib.py": "from tinylib import double\n\ndef test_double():\n    assert double(2) == 4\n"}
    result = _run_pytest(files)
    assert result["status"] == "passed", result["outputTail"]
    note = next(lim for lim in result["limitations"] if lim.startswith("Installed"))
    assert "tinylib (pinned ==0.9)" in note and "not available offline: leftpad" in note


@pytest.mark.skipif(not Path("/opt/wheels").is_dir(), reason="needs the sandbox image's wheelhouse")
def test_a_project_that_needs_httpx_runs_from_the_images_own_wheelhouse() -> None:
    code = ("import httpx\n\n\ndef test_get():\n"
            "    client = httpx.Client(transport=httpx.MockTransport(lambda request: httpx.Response(204)))\n"
            "    assert client.get('http://shop.test/').status_code == 204\n"
            "    assert '.sandbox-home' in httpx.__file__\n")
    result = _run_pytest({"requirements.txt": "httpx>=0.27\npydantic>=2\n", "tests/test_client.py": code})
    assert result["status"] == "passed", result["outputTail"]
    assert result["tests"] == {"passed": 1, "failed": 0, "skipped": 0, "total": 1}
    assert not any(str(lim).startswith("Installed") for lim in result["limitations"])  # type: ignore[attr-defined]
