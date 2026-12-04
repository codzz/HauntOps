"""Discovery over the demo fixture repositories (DEMO DATA, built from demo/*/history), plus adapter safety checks."""

from __future__ import annotations

import json
import re
import subprocess
import sys
import uuid
from pathlib import Path
from typing import Any

import jsonschema
import psycopg
import pytest

from hauntops_worker.discovery import claim_next_discovery, discover, process_discovery
from hauntops_worker.repos import LocalGitRepository, RepositoryUnavailable, open_repository

from .conftest import CONTRACTS, REPO, one

# Head commits of the fixture builds. Fixed author, dates and LF endings make them identical on every machine.
FIXTURE_HEADS = {
    "inventory-service": "e9663d933bbc4d46f727de279a2276c2bd1f428d",
    "sample-ecommerce": "e1bc4c6a2ab8d42214b17f00f42cf2653380180a",
}


@pytest.fixture(scope="session")
def repos_root(tmp_path_factory: pytest.TempPathFactory) -> Path:
    root = tmp_path_factory.mktemp("repos")
    out = subprocess.run([sys.executable, str(REPO / "demo" / "build_fixture_repos.py"), str(root)],
                         capture_output=True, text=True, check=True).stdout
    built = dict(line.split() for line in out.splitlines())
    assert built == FIXTURE_HEADS, "fixture repositories are not deterministic"
    return root


def names(items: list[Any]) -> set[str]:
    return {i.name for i in items}


def test_discovers_a_dotnet_solution(repos_root: Path) -> None:
    result = discover(LocalGitRepository(repos_root, "sample-ecommerce"), "main")
    assert result.commit == FIXTURE_HEADS["sample-ecommerce"]
    assert result.languages[0].name == "C#"
    assert {"ASP.NET Core"} <= names(result.frameworks)
    assert names(result.buildTools) == {"dotnet"}
    assert names(result.testFrameworks) == {"xUnit"}
    assert {m.name for m in result.modules} == {"OrderService", "PaymentService", "CustomerService", "OrderService.Tests"}
    assert "src/OrderService/Program.cs" in names(result.entryPoints)
    assert all(e.name != "tests/OrderService.Tests/Program.cs" for e in result.entryPoints)
    # Every detection names its source file and rule.
    asp = next(f for f in result.frameworks if f.name == "ASP.NET Core")
    assert all(d.path.endswith(".csproj") and "Sdk" in d.rule for d in asp.detectedBy)
    assert any(m.kind == "solution" for m in result.dependencyManifests)


def test_discovers_a_python_package(repos_root: Path) -> None:
    result = discover(LocalGitRepository(repos_root, "inventory-service"), "main")
    assert result.commit == FIXTURE_HEADS["inventory-service"]
    assert [lang.name for lang in result.languages] == ["Python"]
    assert names(result.testFrameworks) == {"pytest"}
    assert names(result.buildTools) == {"pip"}
    assert "inventory/__main__.py" in names(result.entryPoints)
    assert [m.path for m in result.modules] == [""]


def test_languages_without_an_analyzer_are_reported_as_limitations(repos_root: Path) -> None:
    result = discover(LocalGitRepository(repos_root, "inventory-service"), "main")
    support = {s.language: s for s in result.analysisSupport}
    assert support["Python"].supported is False
    assert any(limit.startswith("Python:") and "commit history and diffs only" in limit for limit in result.limitations)


def test_adapter_reads_history_files_and_diffs(repos_root: Path) -> None:
    repo = LocalGitRepository(repos_root, "inventory-service")
    commits = repo.commits("main", None, None, 10)
    assert [c.sha for c in commits][0] == FIXTURE_HEADS["inventory-service"]
    assert len(commits) == 3 and commits[-1].parents == ()
    assert commits[0].parents == (commits[1].sha,)
    diff, truncated = repo.diff(commits[0].sha, 200_000)
    assert not truncated and "diff --git" in diff
    assert all(f in diff for f in commits[0].files_changed)
    assert repo.read_file(commits[0].sha, "pyproject.toml", 10_000) is not None
    assert repo.read_file(commits[0].sha, "does/not/exist.txt", 10_000) is None
    assert repo.read_file(commits[0].sha, "pyproject.toml", 5) is None  # over the size cap
    _, cut = repo.diff(commits[0].sha, 50)
    assert cut


@pytest.mark.parametrize("name", ["../etc", "a/b", "-x", "", "UPPER", ".hidden", "x" * 101])
def test_local_names_cannot_escape_the_root(repos_root: Path, name: str) -> None:
    with pytest.raises(RepositoryUnavailable):
        LocalGitRepository(repos_root, name)


@pytest.mark.parametrize("ref", ["--output=/tmp/x", "-n1", "main..other", "a b", "main;rm"])
def test_refs_cannot_become_git_options(repos_root: Path, ref: str) -> None:
    with pytest.raises(RepositoryUnavailable):
        LocalGitRepository(repos_root, "inventory-service").resolve(ref)


@pytest.mark.parametrize("path", ["../outside", "/etc/passwd", "-p", "a/../../b", "C:/x"])
def test_paths_must_be_repository_relative(repos_root: Path, path: str) -> None:
    with pytest.raises(RepositoryUnavailable):
        LocalGitRepository(repos_root, "inventory-service").read_file("main", path, 1000)


def test_hosts_without_an_adapter_say_why(repos_root: Path) -> None:
    for kind, url, expected in [("None", None, "No repository"), ("GitHub", "https://github.com/o/r", "GitHub integration"),
                                ("Unsupported", "https://git.example.test/r", "not supported"),
                                ("Local", "local:inventory-service", "not configured")]:
        with pytest.raises(RepositoryUnavailable, match=expected):
            open_repository(kind, url, None if kind == "Local" else repos_root)


def _queue(conn: psycopg.Connection[Any], kind: str, url: str | None) -> tuple[uuid.UUID, uuid.UUID]:
    project, record = uuid.uuid4(), uuid.uuid4()
    with conn.transaction(), conn.cursor() as cur:
        cur.execute("""INSERT INTO projects (id, name, repository_url, repository_kind, default_branch, origin, created_at)
                       VALUES (%s, 'discovery test project', %s, %s, 'main', 'Demo', now())""", (project, url, kind))
        cur.execute("""INSERT INTO project_discovery_records (id, project_id, status, attempts, created_at)
                       VALUES (%s, %s, 'Queued', 0, now())""", (record, project))
    return project, record


def test_processing_stores_a_schema_valid_result(conn: psycopg.Connection[Any], repos_root: Path) -> None:
    project, record = _queue(conn, "Local", "local:sample-ecommerce")
    claimed = claim_next_discovery(conn, "w1", 30)
    assert claimed is not None and claimed.id == record
    assert claim_next_discovery(conn, "w2", 30) is None  # a claimed record is not handed out twice

    assert process_discovery(conn, claimed, "w1", repos_root) == "completed"
    row = one(conn, "SELECT * FROM project_discovery_records WHERE id = %s", record)
    assert row["status"] == "Completed" and row["commit_sha"] == FIXTURE_HEADS["sample-ecommerce"]
    schema = json.loads((CONTRACTS / "discovery-result.schema.json").read_text(encoding="utf-8"))
    jsonschema.validate(row["result"], schema)
    assert one(conn, "SELECT last_discovery_at FROM projects WHERE id = %s", project)["last_discovery_at"] is not None


def test_unreadable_repositories_fail_with_the_reason_and_no_retry(conn: psycopg.Connection[Any], repos_root: Path) -> None:
    _, record = _queue(conn, "GitHub", "https://github.com/example/repo")
    claimed = claim_next_discovery(conn, "w1", 30)
    assert claimed is not None
    assert process_discovery(conn, claimed, "w1", repos_root) == "failed"
    row = one(conn, "SELECT status, error, attempts FROM project_discovery_records WHERE id = %s", record)
    assert row["status"] == "Failed" and "GitHub integration" in row["error"] and row["attempts"] == 1


def test_a_worker_that_lost_its_lease_cannot_complete(conn: psycopg.Connection[Any], repos_root: Path) -> None:
    _, record = _queue(conn, "Local", "local:inventory-service")
    claimed = claim_next_discovery(conn, "w1", 30)
    assert claimed is not None
    with conn.transaction():
        conn.execute("UPDATE project_discovery_records SET locked_by = 'w2' WHERE id = %s", (record,))
    assert process_discovery(conn, claimed, "w1", repos_root) == "lease_lost"


# Names that exist only in the demo fixtures. Core code must work for any repository, so it never mentions them.
FIXTURE_TERMS = re.compile(r"sample-ecommerce|inventory-service|SampleShop|OrderMapper|ShippingRegion|warehouse|reservations",
                           re.IGNORECASE)


def test_core_code_never_names_a_demo_fixture() -> None:
    sources = list((REPO / "services" / "ai-worker" / "hauntops_worker").rglob("*.py"))
    sources += [p for p in (REPO / "services" / "api").rglob("*.cs")
                if not {"Seed", "bin", "obj", "HauntOps.Tests"} & set(p.parts)]
    offenders = [str(p.relative_to(REPO)) for p in sources if FIXTURE_TERMS.search(p.read_text(encoding="utf-8"))]
    assert offenders == []
