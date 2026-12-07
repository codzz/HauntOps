# Phase 1: Repository hosts (GitLab, Azure DevOps, GitHub Enterprise) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Projects can use repositories on gitlab.com, a self-hosted GitLab, Azure DevOps (dev.azure.com and *.visualstudio.com) and GitHub Enterprise Server, read-only, for discovery, code mapping, commit history, diffs and the test sandbox.

**Architecture:** The worker already reads code only through `RepositoryAdapter` (`services/ai-worker/hauntops_worker/repos/base.py`). This phase adds two adapters and generalises the GitHub one to any host, and teaches the API to recognise, store and test the new hosts. A shared outbound guard refuses private addresses for user-entered hosts.

**Tech Stack:** ASP.NET Core 10 minimal APIs, EF Core 10 (enums stored as strings, so new enum values need no migration), Python 3.12 with httpx, Next.js 16.

**Spec:** `docs/superpowers/plans/2026-12-06-roadmap.md` (Phase 1 row and the shared decisions) and gaps M5 in `docs/verification/gaps.md`.

## Global Constraints

- Read-only. No adapter calls an endpoint that writes.
- User-entered hosts (self-hosted GitLab, GitHub Enterprise): HTTPS only; refused when any resolved address is private, loopback, link-local or unspecified, unless `HAUNTOPS_ALLOW_PRIVATE_HOSTS=true`.
- Tokens are sent only to the repository's own API host, never put in a URL, log line or error message.
- Archives: at most 50 MB, at most two commits cached in memory (same as GitHub today).
- `RepositoryKind` values added: `GitLab`, `AzureDevOps`, `GitHubEnterprise` (column is varchar(20)). `IntegrationKind` values added: `GitLab`, `AzureDevOps`.
- A repository without a stored token is read anonymously where the host allows it (gitlab.com public projects, public GitHub Enterprise repositories); Azure DevOps needs a token unless the project is public.
- Error messages name the reason plainly and say what to do, in the style of `repos/github.py`.
- No commits mention Claude; commit author is the repository's configured user.

## Review Focus

- A self-hosted URL whose host resolves to 127.0.0.1 or 10.x: refused at save time in the API and again in the worker (DNS can change between the two). Test in Task 1 (both services).
- GitLab project paths with nested groups (`group/sub/project`) and URLs pasted from a branch, file or merge request page (`/-/tree/main/src`): normalised to the project URL. Test in Task 2.
- Azure DevOps URLs in both forms (`https://dev.azure.com/org/project/_git/repo`, `https://org.visualstudio.com/project/_git/repo`, with `DefaultCollection`), and a repo name with spaces encoded as `%20`. Test in Task 2.
- A token that can write: the connection test warns, as GitHub's does. Test in Task 3 (GitLab scopes `api`/`write_repository`; Azure DevOps cannot report scopes, so the test result says so).
- Files with non-UTF-8 bytes, symlinks and paths with spaces in the archive: same results as the local git adapter. Covered by the "same as git" tests in Tasks 4 and 5.

---

### Task 1: Outbound guard (API and worker)

**Files:**
- Create: `services/api/HauntOps.Api/Security/OutboundGuard.cs`
- Create: `services/ai-worker/hauntops_worker/net/__init__.py`, `services/ai-worker/hauntops_worker/net/guard.py`
- Modify: `services/api/HauntOps.Api/Program.cs` (register singleton), `services/ai-worker/hauntops_worker/config.py` (setting), `.env.example`, `docker-compose.yml` (pass `HAUNTOPS_ALLOW_PRIVATE_HOSTS` to api and worker)
- Test: `services/api/HauntOps.Tests/OutboundGuardTests.cs`, `services/ai-worker/tests/test_outbound_guard.py`

**Interfaces:**
- Produces (API): `public sealed class OutboundGuard(IConfiguration config)` with `public Task<string?> CheckAsync(Uri url, CancellationToken ct)`; returns null when allowed, else a user-facing reason. A static `internal static bool IsPrivate(IPAddress address)`.
- Produces (worker): `def check_url(url: str, allow_private: bool) -> None` raising `OutboundRefused(Exception)` with a user-facing message; `def is_private(address: str) -> bool`. Setting `Settings.allow_private_hosts: bool = False` (env `HAUNTOPS_ALLOW_PRIVATE_HOSTS`).

- [ ] **Step 1: Write the failing tests.** API: `Https_public_hosts_pass`, `Http_is_refused` (reason contains "HTTPS"), `Loopback_private_link_local_and_unspecified_are_refused` with `[InlineData]` for `127.0.0.1`, `10.1.2.3`, `172.16.0.1`, `192.168.1.1`, `169.254.169.254`, `0.0.0.0`, `::1`, `fc00::1`, `fe80::1`, `::ffff:10.0.0.1` against `IsPrivate`; `Private_hosts_pass_when_allowed` (config `HAUNTOPS_ALLOW_PRIVATE_HOSTS=true`, `https://127.0.0.1` passes). Worker: the same cases for `is_private` and `check_url` (parametrised), plus `test_hostnames_are_resolved` using `localhost` (refused).
- [ ] **Step 2: Run them and see them fail.** `dotnet test --filter FullyQualifiedName~OutboundGuardTests` → compile error; `uv run pytest tests/test_outbound_guard.py` → ImportError.
- [ ] **Step 3: Implement.** Resolve with `Dns.GetHostAddressesAsync` / `socket.getaddrinfo`; an IP literal host is checked without DNS; map IPv4-mapped IPv6 to IPv4 before checking; refuse if any address is private. Worker uses `ipaddress.ip_address(...).is_private or .is_loopback or .is_link_local or .is_unspecified or .is_reserved`.
- [ ] **Step 4: Run the tests and see them pass.**
- [ ] **Step 5: Commit** `feat: refuse private addresses for user-entered hosts unless allowed`.

### Task 2: Recognise and store the new hosts (API)

**Files:**
- Modify: `services/api/HauntOps.Domain/Enums.cs` (`RepositoryKind { None, Local, GitHub, Unsupported, GitLab, AzureDevOps, GitHubEnterprise }`, `IntegrationKind { GitHub, Jira, Slack, GitLab, AzureDevOps }`)
- Modify: `services/api/HauntOps.Api/Projects/RepositoryUrls.cs`, `services/api/HauntOps.Api/Projects/ProjectEndpoints.cs` (create and update accept `repositoryHost`)
- Test: `services/api/HauntOps.Tests/RepositoryUrlTests.cs` (extend if it exists, else create), `services/api/HauntOps.Tests/ProjectEditTests.cs`

**Interfaces:**
- Produces: `public static (string? Url, RepositoryKind Kind, string? Error) RepositoryUrls.Normalize(string? input, string? host = null)` where `host` is `null`, `"GitLab"` or `"GitHubEnterprise"` (only used for hosts other than github.com, gitlab.com, dev.azure.com and *.visualstudio.com). `KindOf` is removed; callers use the returned kind. Request records gain `string? RepositoryHost`.
- Stored forms: `https://github.com/{owner}/{repo}`; `https://gitlab.com/{path}` and `https://{host}/{path}` (path = groups/project, no trailing `.git`, cut at `/-/`); `https://dev.azure.com/{org}/{project}/_git/{repo}` (visualstudio.com and `DefaultCollection` converted; repo URL-decoded then re-encoded with `Uri.EscapeDataString`); GitHub Enterprise `https://{host}/{owner}/{repo}`.

- [ ] **Step 1: Write the failing tests.** `Normalize` cases (input → url, kind): `https://gitlab.com/g/sub/p.git` → `https://gitlab.com/g/sub/p`, GitLab; `https://gitlab.com/g/p/-/tree/main/src` → `https://gitlab.com/g/p`; `git@gitlab.com:g/p.git` → `https://gitlab.com/g/p`; `https://gitlab.com/g` → error "Use a GitLab project URL such as https://gitlab.com/group/project."; `https://dev.azure.com/o/p/_git/r` → same, AzureDevOps; `https://o.visualstudio.com/DefaultCollection/p/_git/My%20Repo` → `https://dev.azure.com/o/p/_git/My%20Repo`; `https://dev.azure.com/o/p` → error naming the `_git` form; `https://git.example.com/g/p` with host null → Unsupported; with `"GitLab"` → `https://git.example.com/g/p`, GitLab; `https://ghe.example.com/o/r/tree/x` with `"GitHubEnterprise"` → `https://ghe.example.com/o/r`, GitHubEnterprise; `http://git.example.com/g/p` with `"GitLab"` → error containing "HTTPS". Endpoint test: creating a project with `repositoryUrl = "https://gitlab.com/g/p"` stores kind `GitLab`; a self-hosted URL resolving to a private address is refused with 400 on `repositoryUrl` unless private hosts are allowed (use `OutboundGuard` from Task 1).
- [ ] **Step 2: Run them and see them fail.**
- [ ] **Step 3: Implement** `Normalize` and wire `repositoryHost` through create and update; run `OutboundGuard.CheckAsync` for self-hosted kinds only; keep every existing GitHub case unchanged.
- [ ] **Step 4: Run** `dotnet test --filter "FullyQualifiedName~RepositoryUrl|FullyQualifiedName~ProjectEdit|FullyQualifiedName~ProjectTests"` → all pass.
- [ ] **Step 5: Commit** `feat: recognise GitLab, Azure DevOps and GitHub Enterprise repository URLs`.

### Task 3: Integrations and connection tests for the new hosts (API)

**Files:**
- Modify: `services/api/HauntOps.Api/Integrations/IntegrationEndpoints.cs` (`Validate` cases), `services/api/HauntOps.Api/Integrations/ConnectionTester.cs`
- Test: `services/api/HauntOps.Tests/RepositoryHostIntegrationTests.cs`

**Interfaces:**
- `SaveIntegrationRequest` gains nothing new for GitLab and Azure DevOps (the API base comes from the project's repository URL); GitHub gains `string? ApiBase` (GitHub Enterprise: defaults to `https://{host}/api/v3`).
- `ConnectionTester` calls, with the faked `HttpClient` the tests already use (`fixture.Http`): GitLab `GET {base}/api/v4/projects/{url-encoded path}` with header `PRIVATE-TOKEN`, then `GET {base}/api/v4/personal_access_tokens/self` for scopes (warn when scopes contain `api` or `write_repository`); Azure DevOps `GET https://dev.azure.com/{org}/{project}/_apis/git/repositories/{repo}?api-version=7.1` with Basic auth `:{PAT}` (result says "Azure DevOps does not report a token's permissions; use a token with Code (Read) only."); GitHub Enterprise: the existing GitHub test against `ApiBase`.

- [ ] **Step 1: Write the failing tests.** `A_gitlab_token_is_tested_and_write_scopes_are_warned_about` (fake answers 200 for the project and `{"scopes":["read_repository","api"]}` → status Connected, result contains "can also write"); `A_wrong_gitlab_token_fails_with_the_reason` (401 → Failed, "GitLab refused the token"); `An_azure_devops_pat_is_tested` (200 → Connected, request had `Authorization: Basic` of `:pat`); `GitHub_enterprise_is_tested_against_its_own_api` (request URL starts with `https://ghe.example.com/api/v3/`); `The_token_never_appears_in_results_or_audit` (search stored rows for the token string).
- [ ] **Step 2: Run them and see them fail.**
- [ ] **Step 3: Implement** the validation (GitLab and Azure DevOps require the project's repository kind to match, else 400 "Connect a GitLab repository to this project first.") and the tester calls.
- [ ] **Step 4: Run the tests and see them pass.**
- [ ] **Step 5: Commit** `feat: GitLab, Azure DevOps and GitHub Enterprise connection tests`.

### Task 4: GitLab adapter (worker)

**Files:**
- Create: `services/ai-worker/hauntops_worker/repos/gitlab.py`
- Test: `services/ai-worker/tests/test_gitlab.py`

**Interfaces:**
- Produces: `class GitLabRepository` implementing `RepositoryAdapter`; `__init__(self, url: str, token: SecretStr | None, transport: httpx.BaseTransport | None = None, allow_private: bool = False)`; `display_name` = `gitlab:{path}`; `parse_gitlab_url(url: str) -> tuple[str, str]` returning `(base, path)`.
- Calls: `GET {base}/api/v4/projects/{enc}/repository/commits/{ref}` (resolve), `.../repository/archive.tar.gz?sha={sha}` (files; follow no redirects to other hosts), `.../repository/commits?ref_name=&since=&until=&per_page=` (history, `parent_ids`, `authored_date`, `committed_date`, `title`), `.../repository/commits/{sha}/diff` (assemble a unified diff from `diff` fields with `--- a/` / `+++ b/` headers, truncate at `max_bytes`).

- [ ] **Step 1: Write the failing tests** with `FakeGitLab(local: LocalGitRepository)` modelled on `FakeGitHub` in `tests/test_github.py`: `test_the_adapter_reads_the_same_history_and_files_as_git` (resolve, list_files, read_file, commits, diff equal to the local adapter's for the demo repository), `test_nested_group_paths_are_url_encoded` (request path contains `g%2Fsub%2Fp`), `test_public_projects_are_read_without_a_token` (no `PRIVATE-TOKEN` header), `test_provider_errors_are_reported_plainly` parametrised: 401 → "GitLab refused the token", 404 → "not found or not readable", 429 → "rate limit"; `test_private_hosts_are_refused` (`https://127.0.0.1/g/p` raises `RepositoryUnavailable` mentioning `HAUNTOPS_ALLOW_PRIVATE_HOSTS`).
- [ ] **Step 2: Run** `uv run pytest tests/test_gitlab.py` → fails on import.
- [ ] **Step 3: Implement**, reusing the tarball cache approach of `github.py` (extract the shared tar reader into `repos/archive.py` with `class TarCache` if both adapters need it; GitHub keeps its behaviour).
- [ ] **Step 4: Run** the GitLab and GitHub tests → pass.
- [ ] **Step 5: Commit** `feat: read GitLab repositories`.

### Task 5: Azure DevOps adapter (worker)

**Files:**
- Create: `services/ai-worker/hauntops_worker/repos/azure_devops.py`
- Test: `services/ai-worker/tests/test_azure_devops.py`

**Interfaces:**
- Produces: `class AzureDevOpsRepository` implementing `RepositoryAdapter`; `__init__(self, url: str, token: SecretStr | None, transport: httpx.BaseTransport | None = None)`; `display_name` = `azure:{org}/{project}/{repo}`.
- Calls (api-version 7.1, Basic `:{PAT}`): resolve via `.../commits?searchCriteria.itemVersion.version={ref}&searchCriteria.itemVersion.versionType=branch|commit&$top=1`; files via `.../items?scopePath=/&recursionLevel=Full&versionDescriptor.version={sha}&versionDescriptor.versionType=commit&$format=zip` (convert the zip to the same in-memory file map the tar cache uses; `archive()` re-packs it as gzip tar for the sandbox); history via `.../commits?searchCriteria.itemVersion.version={ref}&searchCriteria.fromDate=&searchCriteria.toDate=&$top=`; diff via `.../commits/{sha}/changes` plus the file contents at the commit and its first parent, joined with `difflib.unified_diff` and truncated at `max_bytes`.

- [ ] **Step 1: Write the failing tests** with `FakeAzureDevOps(local)`: `test_the_adapter_reads_the_same_history_and_files_as_git` (diff compared line by line ignoring index lines), `test_repo_names_with_spaces_are_encoded`, `test_archive_is_a_gzip_tar_the_sandbox_can_read` (open with `tarfile` and compare the file list), `test_provider_errors_are_reported_plainly` (203 sign-in page → "Azure DevOps sent a sign-in page: the token is missing or wrong"; 401; 404).
- [ ] **Step 2: Run** → fails on import.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run** → pass.
- [ ] **Step 5: Commit** `feat: read Azure DevOps repositories`.

### Task 6: GitHub Enterprise and wiring the adapters in (worker)

**Files:**
- Modify: `services/ai-worker/hauntops_worker/repos/github.py` (host from the URL; `api_base` default `https://api.github.com` for github.com, `https://{host}/api/v3` otherwise, or the integration's `apiBase`; downloads may follow redirects to `codeload.github.com` or to the same host only)
- Modify: `services/ai-worker/hauntops_worker/repos/__init__.py` (`open_repository` dispatch), `services/ai-worker/hauntops_worker/secrets.py` (helper returning secret and config together), `services/ai-worker/hauntops_worker/discovery.py`, `services/ai-worker/hauntops_worker/processor.py` (pass `allow_private`)
- Test: `services/ai-worker/tests/test_github.py` (GHE cases), `services/ai-worker/tests/test_open_repository.py`

**Interfaces:**
- Consumes: Tasks 1, 4, 5.
- Produces: `open_repository(kind: str, url: str | None, repos_root: Path | None, credentials: Credentials | None = None, github_api_base: str = "https://api.github.com", allow_private: bool = False, integration_config: Callable[[str], dict[str, Any]] | None = None) -> RepositoryAdapter`; kinds `GitLab` and `AzureDevOps` use their adapters with the stored `GitLab`/`AzureDevOps` credential (anonymous when not configured, same rule as GitHub); `GitHubEnterprise` uses `GitHubRepository` with the `GitHub` credential and `apiBase` from its config.
- Unsupported message becomes: "This repository host is not supported. Supported: GitHub, GitHub Enterprise, GitLab and Azure DevOps."

- [ ] **Step 1: Write the failing tests:** `test_each_kind_opens_its_adapter` (parametrised kind → class), `test_a_stored_token_that_cannot_be_read_is_an_error` for GitLab and Azure DevOps, `test_github_enterprise_uses_its_api_base_and_same_host_downloads` (fake on `ghe.example.com`; a redirect to another host is not followed), and an investigation test mirroring `test_an_investigation_reads_a_github_repository_with_the_stored_credential` for GitLab.
- [ ] **Step 2: Run** → fail.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run** the whole worker suite `uv run pytest -q` → all pass.
- [ ] **Step 5: Commit** `feat: open GitLab, Azure DevOps and GitHub Enterprise repositories in discovery and investigations`.

### Task 7: Web, docs and release notes

**Files:**
- Modify: `apps/web/src/lib/types.ts` (`RepositoryKind` and `IntegrationKind` unions), `apps/web/src/app/(app)/projects/new/page.tsx` (host choice shown only for URLs that are not github.com, gitlab.com or Azure DevOps: "This is a self-hosted GitLab" / "This is GitHub Enterprise Server"), `apps/web/src/components/project-settings-card.tsx` (same choice), `apps/web/src/app/(app)/integrations/page.tsx` (GitLab and Azure DevOps cards; GitHub card gains "API address (GitHub Enterprise only)"; GitLab and Azure DevOps leave the Planned list)
- Modify: `docs/repositories.md` (a section per host: URL forms, token type and scopes, anonymous access, private hosts switch), `CHANGELOG.md`, `docs/verification/gaps.md` (M5 Fixed, with "not checked against real accounts"), `README.md` (features, integrations table, test counts)
- Test: `apps/web/e2e/repository-hosts.spec.ts`

- [ ] **Step 1: Write the failing browser test:** the wizard accepts `https://gitlab.com/group/project/-/tree/main`, shows "GitLab" as the host and the stored URL `https://gitlab.com/group/project`; a URL on another host shows the self-hosted choice; the Integrations page shows GitLab and Azure DevOps cards and no longer lists them as planned.
- [ ] **Step 2: Run** `npx playwright test e2e/repository-hosts.spec.ts` against a stack built from the working tree → fails.
- [ ] **Step 3: Implement** the UI and docs.
- [ ] **Step 4: Run** lint, `tsc`, build, the new spec and `project-settings.spec.ts` → pass. Run the full API and worker suites, `scripts/export-schema.ps1 -Check` and `scripts/generate-contracts.ps1 -Check`.
- [ ] **Step 5: Commit** `feat: choose GitLab, Azure DevOps or GitHub Enterprise in the UI; docs`.
