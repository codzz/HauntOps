# Phase 3: CI/CD history — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Investigations read deployment and pipeline runs from GitHub Actions, GitLab CI, Azure Pipelines and Jenkins, and the analyst's release hypothesis uses those records instead of a keyword match in logs.

**Architecture:** Four new integration kinds. GitHub Actions, GitLab CI and Azure Pipelines reuse the project's repository host and its saved read-only credential (anonymous for public repositories), so their settings are only which pipelines count as deployments. Jenkins has its own server, credential and job list. A new `deployment_investigator` stage (after metrics, before code) reads runs from 24 hours before the incident start to the end of the window through one `DeploymentSource` protocol and stores each relevant run as `Deployment` evidence. The analyst builds the deployment hypothesis from those runs and links a run that shipped the suspect commit to the code-change hypothesis.

**Tech Stack:** ASP.NET Core 10 / EF Core 10, Python 3.12 worker (httpx, pytest), Next.js 16, Playwright.

**Spec:** `docs/superpowers/plans/2026-12-06-roadmap.md` (Phase 3 row; "one `DeploymentSource` protocol returning runs (id, pipeline, status, commit, started, finished, url); the analyst's release hypothesis uses them").

## Global Constraints

- Read only. GitHub `GET /repos/{o}/{r}/actions/runs`; GitLab `GET /projects/:id/pipelines`; Azure DevOps `GET /_apis/build/builds`; Jenkins `GET /job/{name}/api/json`. Nothing else.
- User-entered hosts (Jenkins, self-hosted GitLab, GitHub Enterprise) go through `OutboundGuard` / `check_url` + `guarded_transport`; a saved credential never follows a changed server address (Phase 2 rule).
- Pulled text (run names, branch names) is untrusted and redacted; a source that cannot be read is a limitation; any unexpected answer shape becomes `SourceUnavailable`, never a failed job; every request has the 60-second overall cap from `logsources.base.send`.
- Credentials: encrypted, write-only; repository-host CI kinds store no credential of their own.
- Tested against fake APIs only; say so in the docs.
- Commits as Ajith joseph; no mention of Claude; never stage `.claude`, `apps/web/video/`, `docs/video/`, `controls.spec.ts`.

## Decisions (my calls)

- **Kinds:** `GitHubActions`, `GitLabCi`, `AzurePipelines`, `Jenkins`. The first three are offered only when the project's repository is on that host (GitHub Actions for GitHub and GitHub Enterprise) and reuse that host's integration secret and API base. Without a saved repository token, GitHub and GitLab are read anonymously (public repositories only); Azure Pipelines needs the Azure DevOps token with Build (Read).
- **Which runs are deployments:** setting `pipelines`, a list of up to 20 names (GitHub workflow name or file name, GitLab pipeline name or `ref`, Azure Pipelines definition name, Jenkins job name). Empty list (not allowed for Jenkins): every run on the default branch.
- **Window:** from 24 hours before the incident start (or window start when none) to the window end. At most 100 runs per source; at most 10 become evidence: the last 5 successful ones before the start, every failed or running one in the hour before the start, and the first one after it.
- **Status values:** `succeeded`, `failed`, `cancelled`, `running`, `other`, mapped per provider.
- **Evidence:** type `Deployment`, provider `deployment_investigator`, reliability 0.9 for a finished run ("Recorded by {provider}."), 0.6 for one still running; `occurred_at` = finished (else started); metadata `{kind: "deployment_run", provider, pipeline, runId, status, commit, branch, startedAt, finishedAt, url}`.
- **Analyst:** the deployment hypothesis is supported by the last successful run that finished within 2 hours before the start (plus the top error group); it is contradicted when no run finished in the 24 hours before the start and a source was read. A run whose commit equals the leading code-change commit is added to that hypothesis's support. The log keyword match stays as weaker support when no source is connected. "Deployment records listing what the release contained" leaves `missing` when a source was read.
- **Report:** each deployment evidence item appears on the timeline ("Deployed: …" / "Pipeline failed: …").

## Review Focus

1. A GitHub repository without a saved token: Actions is read anonymously; a 404 for a private repository says a token with Actions: read is needed.
2. A run without a commit or finish time: kept, with what is known; never crashes sorting.
3. Pipeline names with odd characters: compared as plain strings, never put in a URL path except Jenkins job names, which are percent-encoded per path segment (folders `a/b` become `/job/a/job/b`).
4. Moving the repository to another host removes the CI integration of the old host (same reconciliation as Phase 1).
5. Jenkins answering HTML (a sign-in page) or a CSRF crumb error: a limitation naming Jenkins.

---

### Task 1: Schema — kinds and `Deployment` evidence
- Enums `IntegrationKind` (+4), `EvidenceType.Deployment`; contract `evidence-item` enum; generated contracts; web `types.ts` unions, evidence icon; hide the new kinds on the Integrations page until Task 6. No migration needed (strings).
- Test: `RepositoryHostIntegrationTests`-style check that the list endpoint returns the four kinds; API build; worker `EvidenceType` literal.
- Commit `feat: CI/CD integration kinds and Deployment evidence`.

### Task 2: API — save and test the four kinds
- `Integrations/DeploymentSettings.cs`: `Validate(kind, settings, project, secret, hasStoredSecret) -> (errors, config, usesSecret)`. Repository-host kinds: repository kind must match (error key `repository`), `pipelines` ≤ 20 names of ≤ 200 chars, no secret allowed. Jenkins: `baseUrl` (HTTPS, guard), `jobs` 1–20 (`[A-Za-z0-9 ._()/-]`, no `..`), `auth` none|basic, credential `user:apitoken` rules and the changed-address rule from Phase 2.
- `ConnectionTester.Deployments.cs`: GitHub `GET {apiBase}/repos/{o}/{r}/actions/runs?per_page=1` with the GitHub integration's token if saved; GitLab `GET {base}/api/v4/projects/{path}/pipelines?per_page=1`; Azure `GET https://dev.azure.com/{org}/{project}/_apis/build/builds?$top=1&api-version=7.1`; Jenkins `GET {base}/job/{a}/job/{b}/api/json?tree=name` per job (first failure reported). Non-JSON → "not the … API".
- Reconcile: when the repository URL changes host, delete `GitHubActions`/`GitLabCi`/`AzurePipelines` rows that no longer match (extend `ReconcileRepositoryIntegrationsAsync`), audited.
- Tests `DeploymentIntegrationTests.cs`: save rules per kind, wrong host refused, anonymous GitHub test sends no Authorization, saved GitHub token is used for Actions, Jenkins folder path encoding, Jenkins HTML answer, changed Jenkins address needs the credential again, repository move removes the old host's CI row.
- Commit `feat: save and test GitHub Actions, GitLab CI, Azure Pipelines and Jenkins`.

### Task 3: Worker — deployment sources
- `hauntops_worker/deployments/{__init__,base,github_actions,gitlab_ci,azure_pipelines,jenkins}.py`. `base.DeploymentRun(provider, pipeline, run_id, status, commit, branch, started_at, finished_at, url)` frozen; `DeploymentSource` protocol `name`, `runs(start, end, limit) -> list[DeploymentRun]`; reuse `logsources.base` `send`, `client`, `as_dict`, `as_list`, `parse_time`, `clean`, `SourceUnavailable`.
- `open_deployment_sources(conn, project_id, key, allow_private, github_api_base, project) -> (sources, notes)`.
- Tests `test_deployment_sources.py` with MockTransport per provider: mapping and status, pipeline filter, default-branch filter when empty, wrong shapes raise only `SourceUnavailable`, Jenkins folder encoding and epoch-millisecond times, private host refused.
- Commit `feat: read CI/CD runs from GitHub Actions, GitLab CI, Azure Pipelines and Jenkins`.

### Task 4: Worker — deployment investigator stage
- Contract `deployment-investigator-output.schema.json` (envelope like metrics, plus `sources: [{name, runs, kept}]`); `agents/deployment_investigator.py` `investigate(sources, start, end, anchor, open_notes) -> (output, evidence)`; graph node after metrics; event label.
- Tests: selection rule (last 5 successes, failures in the hour before, first after), unavailable without sources, failure of one source is a limitation, all fail → failed, graph order.
- Commit `feat: deployment history in investigations`.

### Task 5: Analyst and report use deployment records
- `analyst_critic.py`: deployment hypothesis from `Deployment` evidence per the rule above; suspect-commit link; keyword fallback; `missing` text. `report.py`: timeline entries.
- Tests in `test_analyst_critic.py` / `test_report_metrics.py`-style unit tests: supported by a run 30 minutes before; contradicted when a source was read and nothing deployed in 24 h; commit link; keyword fallback unchanged.
- Commit `feat: the analyst weighs deployment records`.

### Task 6: Web
- `components/deployment-integration-card.tsx` (pipelines list for host kinds, "uses the {host} credential" note; Jenkins address, auth, jobs, credential); Integrations page "CI/CD" section; Planned section removed when empty; e2e `deployment-integrations.spec.ts`.
- Commit `feat: configure CI/CD history in the UI`.

### Task 7: Docs and final
- `docs/deployments.md`, integrations/README/CHANGELOG/gaps/AGENT updates, counts; full suites; whole-branch review; fix pass.
