"""
Benchmark repositories (BENCHMARK DATA) are built next to the demo ones when HAUNTOPS_BENCHMARK_DIR is set. Uses the
committed demo/ and benchmark/scenarios/ fixtures; no database.
"""

from __future__ import annotations

import subprocess
from pathlib import Path

import pytest

from hauntops_worker.config import Settings
from hauntops_worker.main import build_demo_repositories

ROOT = Path(__file__).resolve().parents[3]
DEMO = ROOT / "demo"
SCENARIOS = ROOT / "benchmark" / "scenarios"


def _settings(repos: Path, benchmark: Path | None) -> Settings:
    return Settings(database_url="postgresql://unused", recordings_dir=repos / "recordings", repos_root=repos,
                    demo_dir=DEMO, benchmark_dir=benchmark)


def _subject(repo: Path) -> str:
    return subprocess.run(["git", "log", "-1", "--format=%s"], cwd=repo, check=True, capture_output=True, text=True).stdout.strip()


@pytest.mark.skipif(not SCENARIOS.is_dir(), reason="benchmark scenarios are not in this checkout")
def test_benchmark_dir_builds_every_scenario_repository_next_to_the_demo_ones(tmp_path: Path) -> None:
    build_demo_repositories(_settings(tmp_path, SCENARIOS))

    assert (tmp_path / "sample-ecommerce" / ".git").is_dir()
    scenarios = sorted(p.name for p in SCENARIOS.iterdir() if (p / "history").is_dir())
    assert len(scenarios) == 25
    for name in scenarios:
        assert (tmp_path / name / ".git").is_dir(), name
        assert _subject(tmp_path / name)


def test_without_benchmark_dir_only_the_demo_repositories_are_built(tmp_path: Path) -> None:
    build_demo_repositories(_settings(tmp_path, None))

    assert (tmp_path / "sample-ecommerce" / ".git").is_dir()
    assert not (tmp_path / "b01").exists()


def test_a_missing_benchmark_dir_does_not_stop_the_demo_build(tmp_path: Path) -> None:
    build_demo_repositories(_settings(tmp_path, tmp_path / "no-such-dir"))

    assert (tmp_path / "sample-ecommerce" / ".git").is_dir()


def test_from_env_reads_the_benchmark_dir(monkeypatch: pytest.MonkeyPatch) -> None:
    monkeypatch.setenv("HAUNTOPS_DATABASE_URL", "postgresql://unused")
    monkeypatch.setenv("HAUNTOPS_BENCHMARK_DIR", "/benchmark")
    assert Settings.from_env().benchmark_dir == Path("/benchmark")
