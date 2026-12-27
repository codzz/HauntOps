"""retry.sh wraps the image build's package downloads, which registries sometimes refuse with 429."""
import shutil
import subprocess
from pathlib import Path

import pytest

SCRIPT = Path(__file__).resolve().parents[1] / "retry.sh"
SH = shutil.which("sh")

pytestmark = pytest.mark.skipif(SH is None, reason="needs a POSIX shell")


def run(tmp_path, command, delays="0 0"):
    return subprocess.run(
        [SH, str(SCRIPT), SH, "-c", command],
        cwd=tmp_path, capture_output=True, text=True, timeout=30,
        env={"PATH": str(Path(SH).parent), "RETRY_DELAYS": delays},
    )


def attempts(tmp_path):
    return len((tmp_path / "calls").read_text().splitlines())


def test_a_command_that_succeeds_runs_once(tmp_path):
    assert run(tmp_path, "echo x >> calls").returncode == 0
    assert attempts(tmp_path) == 1


def test_a_command_that_fails_at_first_is_retried_until_it_succeeds(tmp_path):
    result = run(tmp_path, 'echo x >> calls; [ "$(grep -c x calls)" -ge 3 ]')
    assert result.returncode == 0
    assert attempts(tmp_path) == 3


def test_a_command_that_keeps_failing_returns_its_exit_code(tmp_path):
    result = run(tmp_path, "echo x >> calls; exit 7")
    assert result.returncode == 7
    assert attempts(tmp_path) == 3
    assert "giving up" in result.stderr
