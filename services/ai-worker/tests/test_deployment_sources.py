"""CI/CD run adapters against fake GitHub, GitLab, Azure DevOps and Jenkins APIs. No network; all runs are test data."""

from __future__ import annotations

from datetime import UTC, datetime, timedelta

import httpx
import pytest
from pydantic import SecretStr

from hauntops_worker.deployments.azure_pipelines import AzurePipelinesSource
from hauntops_worker.deployments.github_actions import GitHubActionsSource
from hauntops_worker.deployments.gitlab_ci import GitLabCiSource
from hauntops_worker.deployments.jenkins import JenkinsSource
from hauntops_worker.logsources import SourceUnavailable

START = datetime(2026, 12, 1, 8, 0, tzinfo=UTC)
END = datetime(2026, 12, 1, 12, 0, tzinfo=UTC)
SHA = "a" * 40


def _github_runs(_: httpx.Request) -> httpx.Response:
    return httpx.Response(200, json={"total_count": 3, "workflow_runs": [
        {"id": 11, "name": "Deploy", "path": ".github/workflows/deploy.yml", "status": "completed", "conclusion": "success",
         "head_sha": SHA, "head_branch": "main", "run_started_at": "2026-12-01T09:00:00Z", "updated_at": "2026-12-01T09:06:00Z",
         "html_url": "https://github.com/acme/shop/actions/runs/11"},
        {"id": 12, "name": "CI", "path": ".github/workflows/ci.yml", "status": "completed", "conclusion": "failure",
         "head_sha": "b" * 40, "head_branch": "feature", "run_started_at": "2026-12-01T09:30:00Z", "updated_at": "2026-12-01T09:40:00Z",
         "html_url": "https://github.com/acme/shop/actions/runs/12"},
        {"id": 13, "name": "Release", "path": ".github/workflows/release.yml", "status": "in_progress", "conclusion": None,
         "head_sha": "c" * 40, "head_branch": "main", "run_started_at": "2026-12-01T10:00:00Z", "updated_at": "2026-12-01T10:01:00Z",
         "html_url": "https://github.com/acme/shop/actions/runs/13"},
    ]})


def test_github_actions_maps_runs_and_filters_by_workflow_name_or_file() -> None:
    seen: list[httpx.Request] = []

    def handler(request: httpx.Request) -> httpx.Response:
        seen.append(request)
        return _github_runs(request)

    source = GitHubActionsSource("https://api.github.com", "acme", "shop", SecretStr("ghp_test"), ["Deploy", "release.yml"], "main",
                                 transport=httpx.MockTransport(handler))
    runs = source.runs(START, END, 100)
    assert [(r.run_id, r.pipeline, r.status) for r in runs] == [("11", "Deploy", "succeeded"), ("13", "Release", "running")]
    first = runs[0]
    assert (first.commit, first.branch, first.provider) == (SHA, "main", "GitHub Actions")
    assert first.started_at == datetime(2026, 12, 1, 9, 0, tzinfo=UTC) and first.finished_at == datetime(2026, 12, 1, 9, 6, tzinfo=UTC)
    assert runs[1].finished_at is None
    params = seen[0].url.params
    assert params["created"] == "2026-12-01T08:00:00+00:00..2026-12-01T12:00:00+00:00" and params["per_page"] == "100"
    assert seen[0].headers["authorization"] == "Bearer ghp_test"


def test_without_a_pipeline_list_every_run_on_the_default_branch_counts() -> None:
    runs = GitHubActionsSource("https://api.github.com", "acme", "shop", None, [], "main", transport=httpx.MockTransport(_github_runs)).runs(START, END, 100)
    assert [r.run_id for r in runs] == ["11", "13"]


def test_github_actions_private_repository_without_token_names_the_permission() -> None:
    source = GitHubActionsSource("https://api.github.com", "acme", "shop", None, [], "main",
                                 transport=httpx.MockTransport(lambda _: httpx.Response(404)))
    with pytest.raises(SourceUnavailable, match="Actions: read"):
        source.runs(START, END, 100)


def test_gitlab_ci_maps_pipelines() -> None:
    seen: list[httpx.Request] = []

    def handler(request: httpx.Request) -> httpx.Response:
        seen.append(request)
        return httpx.Response(200, json=[
            {"id": 501, "status": "success", "ref": "main", "sha": SHA, "name": "deploy-production",
             "created_at": "2026-12-01T09:00:00Z", "updated_at": "2026-12-01T09:20:00Z", "web_url": "https://gitlab.com/acme/shop/-/pipelines/501"},
            {"id": 502, "status": "canceled", "ref": "main", "sha": "d" * 40, "created_at": "2026-12-01T10:00:00Z",
             "updated_at": "2026-12-01T10:01:00Z", "web_url": "https://gitlab.com/acme/shop/-/pipelines/502"},
        ])

    runs = GitLabCiSource("https://gitlab.com", "acme/shop", SecretStr("glpat-test"), [], "main",
                          transport=httpx.MockTransport(handler)).runs(START, END, 100)
    assert [(r.run_id, r.pipeline, r.status) for r in runs] == [("501", "deploy-production", "succeeded"), ("502", "main", "cancelled")]
    assert runs[0].finished_at == datetime(2026, 12, 1, 9, 20, tzinfo=UTC)
    assert seen[0].url.raw_path.split(b"?")[0] == b"/api/v4/projects/acme%2Fshop/pipelines"
    assert seen[0].url.params["updated_after"] == START.isoformat() and seen[0].headers["private-token"] == "glpat-test"


def test_azure_pipelines_maps_builds_and_filters_by_definition() -> None:
    seen: list[httpx.Request] = []

    def handler(request: httpx.Request) -> httpx.Response:
        seen.append(request)
        return httpx.Response(200, json={"count": 2, "value": [
            {"id": 77, "buildNumber": "20261201.3", "status": "completed", "result": "partiallySucceeded", "sourceVersion": SHA,
             "sourceBranch": "refs/heads/main", "startTime": "2026-12-01T09:00:00Z", "finishTime": "2026-12-01T09:15:00Z",
             "definition": {"name": "web-release"}, "_links": {"web": {"href": "https://dev.azure.com/acme/Shop/_build/results?buildId=77"}}},
            {"id": 78, "status": "completed", "result": "succeeded", "definition": {"name": "nightly"}, "sourceBranch": "refs/heads/main",
             "startTime": "2026-12-01T09:30:00Z", "finishTime": "2026-12-01T09:40:00Z"},
        ]})

    runs = AzurePipelinesSource("acme", "My Shop", SecretStr("pat"), ["web-release"], "main", transport=httpx.MockTransport(handler)).runs(START, END, 100)
    (run,) = runs
    assert (run.run_id, run.pipeline, run.status, run.branch, run.commit) == ("77", "web-release", "failed", "main", SHA)
    assert run.url == "https://dev.azure.com/acme/Shop/_build/results?buildId=77"
    assert seen[0].url.raw_path.split(b"?")[0] == b"/acme/My%20Shop/_apis/build/builds"
    assert seen[0].url.params["minTime"] == START.isoformat() and seen[0].url.params["api-version"] == "7.1"
    assert seen[0].headers["authorization"].startswith("Basic ")


def test_jenkins_reads_each_job_with_folders_and_epoch_milliseconds() -> None:
    seen: list[httpx.Request] = []
    started = int((START + timedelta(hours=1)).timestamp() * 1000)

    def handler(request: httpx.Request) -> httpx.Response:
        seen.append(request)
        return httpx.Response(200, json={"builds": [
            {"number": 42, "result": "SUCCESS", "building": False, "timestamp": started, "duration": 120_000,
             "url": "https://8.8.8.8:8443/job/team/job/api%20deploy/42/",
             "actions": [{}, {"lastBuiltRevision": {"SHA1": SHA, "branch": [{"name": "origin/main"}]}}]},
            {"number": 43, "result": None, "building": True, "timestamp": started + 3_600_000, "duration": 0, "url": "u", "actions": []},
            {"number": 1, "result": "FAILURE", "building": False, "timestamp": 1_000, "duration": 1, "url": "old", "actions": []},
        ]})

    source = JenkinsSource({"baseUrl": "https://8.8.8.8:8443", "auth": "basic", "jobs": ["team/api deploy"]}, SecretStr("bot:token"),
                           transport=httpx.MockTransport(handler))
    runs = source.runs(START, END, 100)
    assert [(r.run_id, r.status) for r in runs] == [("42", "succeeded"), ("43", "running")]  # build 1 is outside the window
    assert runs[0].finished_at == START + timedelta(hours=1, minutes=2)
    assert (runs[0].commit, runs[0].branch, runs[0].pipeline) == (SHA, "origin/main", "team/api deploy")
    assert seen[0].url.raw_path.startswith(b"/job/team/job/api%20deploy/api/json")
    assert seen[0].headers["authorization"].startswith("Basic ")


def test_jenkins_sign_in_page_is_a_limitation() -> None:
    source = JenkinsSource({"baseUrl": "https://8.8.8.8:8443", "auth": "none", "jobs": ["deploy"]}, None,
                           transport=httpx.MockTransport(lambda _: httpx.Response(200, text="<html>login</html>")))
    with pytest.raises(SourceUnavailable, match="Jenkins"):
        source.runs(START, END, 100)


def test_jenkins_private_host_refused_unless_allowed() -> None:
    with pytest.raises(SourceUnavailable, match="HAUNTOPS_ALLOW_PRIVATE_HOSTS"):
        JenkinsSource({"baseUrl": "https://10.0.0.8", "auth": "none", "jobs": ["deploy"]}, None)


@pytest.mark.parametrize("answer", [{"workflow_runs": "x"}, {"workflow_runs": [1, {"id": {"a": 1}, "run_started_at": 5}]}, [1]])
def test_wrong_shapes_raise_only_source_unavailable(answer: object) -> None:
    source = GitHubActionsSource("https://api.github.com", "acme", "shop", None, [], "main",
                                 transport=httpx.MockTransport(lambda _: httpx.Response(200, json=answer)))
    try:
        source.runs(START, END, 100)
    except SourceUnavailable:
        pass


def test_open_deployment_sources_uses_the_repository_hosts_token_and_jenkins_settings(conn: object) -> None:
    import json
    import uuid

    from hauntops_worker.deployments import open_deployment_sources
    from hauntops_worker.secrets import protect

    from .conftest import seed_job

    key = bytes(range(32))
    ids = seed_job(conn)  # type: ignore[arg-type]
    github_id, jenkins_id = uuid.uuid4(), uuid.uuid4()
    with conn.transaction(), conn.cursor() as cur:  # type: ignore[attr-defined]
        cur.execute("UPDATE projects SET repository_kind = 'GitHub', repository_url = 'https://github.com/acme/shop' WHERE id = %s", (ids["project"],))
        for row_id, kind, config, secret in [
            (github_id, "GitHub", {"repository": "acme/shop"}, "ghp_test_token"),
            (uuid.uuid4(), "GitHubActions", {"pipelines": ["Deploy"]}, None),
            (jenkins_id, "Jenkins", {"baseUrl": "https://8.8.8.8:8443", "auth": "basic", "jobs": ["deploy"]}, "bot:token"),
        ]:
            cur.execute("""INSERT INTO integrations (id, project_id, kind, config, secret_ciphertext, status, created_at, updated_at)
                           VALUES (%s, %s, %s, %s::jsonb, %s, 'NotTested', now(), now())""",
                        (row_id, ids["project"], kind, json.dumps(config),
                         protect(key, secret, f"integration:{row_id}:{kind}") if secret else None))

    sources, notes = open_deployment_sources(conn, ids["project"], key, False, "https://api.github.com")  # type: ignore[arg-type]
    assert notes == []
    assert sorted(s.name for s in sources) == ["github-actions", "jenkins"]
    actions = next(s for s in sources if s.name == "github-actions")
    assert actions._token is not None and actions._token.get_secret_value() == "ghp_test_token"  # noqa: SLF001
    assert actions._pipelines == ["Deploy"]  # noqa: SLF001

    sources, notes = open_deployment_sources(conn, ids["project"], None, False, "https://api.github.com")  # type: ignore[arg-type]
    assert [s.name for s in sources] == []
    assert any("HAUNTOPS_ENCRYPTION_KEY" in n for n in notes)


def test_jenkins_keeps_the_newest_builds_when_cut() -> None:
    base = int(START.timestamp() * 1000)

    def handler(_: httpx.Request) -> httpx.Response:
        return httpx.Response(200, json={"builds": [{"number": n, "result": "SUCCESS", "timestamp": base + n * 600_000, "duration": 1}
                                                    for n in (1, 2, 3)]})

    source = JenkinsSource({"baseUrl": "https://8.8.8.8:8443", "auth": "none", "jobs": ["deploy"]}, None, transport=httpx.MockTransport(handler))
    assert [r.run_id for r in source.runs(START, END, 2)] == ["2", "3"]
    assert source.truncated is True


def test_github_filters_by_branch_on_the_server_and_flags_a_full_page() -> None:
    seen: list[httpx.Request] = []

    def handler(request: httpx.Request) -> httpx.Response:
        seen.append(request)
        return _github_runs(request)

    source = GitHubActionsSource("https://api.github.com", "acme", "shop", None, [], "main", transport=httpx.MockTransport(handler))
    runs = source.runs(START, END, 3)
    assert seen[0].url.params["branch"] == "main"
    assert source.truncated is True  # three runs asked for, three returned: there may be more
    assert all(r.matched_by == "default_branch" for r in runs)
    listed = GitHubActionsSource("https://api.github.com", "acme", "shop", None, ["Deploy"], "main", transport=httpx.MockTransport(handler))
    assert [r.matched_by for r in listed.runs(START, END, 100)] == ["pipelines"]
    assert "branch" not in seen[-1].url.params and listed.truncated is False
