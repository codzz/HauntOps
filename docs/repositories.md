# Repositories and project discovery

A project can point at one repository. Discovery reads the head of the project's default branch and records what the files show: languages, frameworks, build tools, test frameworks, dependency manifests, entry points and modules. Every detection names the file and rule that produced it. The result follows `contracts/discovery-result.schema.json`.

## Repository kinds

| Kind | Set by | Readable today |
|---|---|---|
| `GitHub` | a `https://github.com/...` URL on project creation (branch and file links, `.git` URLs and SSH remotes are normalised) | Yes. Public repositories are read without a token; private ones need a read-only token saved on the Integrations page (see below). |
| `Unsupported` | any other http(s) URL | No. Discovery fails and says the host is not supported. |
| `Local` | the demo profile seeder only (`local:<name>`) | Yes, from `HAUNTOPS_REPOS_ROOT` on the worker. |
| `None` | no URL | Discovery is not offered. |

Users cannot set a `local:` reference through the API, so a project cannot point the worker at arbitrary folders.

## GitHub repositories

The worker reads GitHub repositories through the REST API. With a stored token (decrypted with `HAUNTOPS_ENCRYPTION_KEY`, which the worker and API must share) it needs read access only: Contents and Metadata. Without a token it reads anonymously, which works for public repositories within GitHub's limit of 60 requests an hour; a private or missing repository then fails with a message to add a token. A token that is stored but cannot be read is an error, never a silent fallback to anonymous access.

- Files of a commit come from one tarball download, kept in memory for at most two commits (50 MB compressed, 400 MB unpacked). GitHub redirects the download to `codeload.github.com`; the worker follows that host only, over HTTPS, and does not send the token there.
- Commit history uses `GET /repos/{owner}/{repo}/commits` and one `GET /commits/{sha}` per commit (at most 20 per investigation). Diffs use the diff media type.
- Symbolic links in the tarball are skipped. 401, 403 (including an exhausted rate limit) and 404 are reported as limitations with the reason; the token never appears in messages, outputs or events.
- `HAUNTOPS_GITHUB_API_BASE` (worker) and `Integrations__GitHubApiBase` (API) can point at another API host; the defaults are `https://api.github.com`.

The tests run the adapter against a fake GitHub API that serves a demo fixture repository, and check that it returns the same commits, files and diffs as git.

## How it runs

1. `POST /api/v1/projects/{id}/discover` queues a row in `project_discovery_records`. At most one run per project is queued or running; a second request returns the active run.
2. The worker claims the row with `FOR UPDATE SKIP LOCKED`, reads the repository through a repository adapter, and runs each ecosystem detector in `services/ai-worker/hauntops_worker/languages/`.
3. The result is stored on the row, and `projects.last_discovery_at` is updated. `GET /api/v1/projects/{id}/discovery` returns the latest run (204 if none ran).

A repository that cannot be read fails at once with the reason. Other errors are retried up to 3 attempts.

## Limits and safety

- Local repository names must match `^[a-z0-9][a-z0-9._-]{0,99}$` and resolve to a direct child of the repository root.
- Branch, tag and commit names are checked before use and can never become git options. File paths must be repository-relative.
- git runs read-only commands only, with a 20-second timeout, no hooks, no pager, no system or global config and no terminal prompts.
- At most 20,000 files are listed and manifests over 512 KB are skipped. Both cases are reported as limitations.
- Languages without a code analyzer are listed under limitations: investigations of those languages use commit history and diffs only. Discovery reports per language whether an analyzer exists.

## Code analyzers

Analyzers parse source files into symbols (types, functions, methods, constructors, properties with their line ranges) and recognise stack frames in log text. They only parse; repository code is never imported, compiled or run. The contract is `contracts/code-analysis.schema.json`.

| Language | Analyzer | Frames recognised |
|---|---|---|
| C# | Tree-sitter (`tree-sitter-c-sharp`) | `at Namespace.Type.Method(args)`, optionally `in path:line N` |
| TypeScript | Tree-sitter (`tree-sitter-typescript`, also `.tsx`) | `at fn (path.ts:line:col)` and `at path.ts:line:col` |
| Python | standard library `ast` | `File "path", line N, in fn` |

A frame maps to a symbol in this order: file and line (the deployed path may carry a prefix, so files are ranked by shared trailing path segments), then qualified name, then name only (marked as a weak match). Ambiguous paths, frames from libraries or the runtime, files over 256 KB, files that fail to parse, and languages without an analyzer are all reported as limitations instead of guessed. Analyzer modules live in `services/ai-worker/hauntops_worker/analyzers/`; the index and matcher there never name a language.

## Code investigator

The code investigator is the investigation stage after the log investigator. It calls no model; its output follows `contracts/code-investigator-output.schema.json`.

1. It reads the raw log records cited by this investigation's log evidence (project-scoped) and extracts stack frames from them.
2. It indexes the head of the default branch and maps each frame to a symbol (see Code analyzers above).
3. It lists commits from 7 days before the incident start to the end of the triage window (at most 20) and parses each diff. A commit whose changed lines fall inside a suspect symbol is marked as touching it. A commit that creates the file is recorded as introducing the symbol, not changing it.
4. Evidence: per suspect symbol, an `Analyzer` item (frame to symbol, reliability 0.85 for file and line, 0.75 for qualified name, 0.4 for name only, minus 0.15 when ambiguous) and a `SourceFile` item (the declaration's source at head, reliability 0.95). Per commit, a `Commit` item (reliability 0.9) with the diff of the suspect files as the excerpt.

Suspects changed most recently before the incident are listed first, then commits that touch suspects. Every finding about a commit says it is a correlation, not proof of cause. Without log evidence, or without frames in a supported format, the stage still lists commits and reports what is missing. Without a readable repository the stage is `unavailable` and says why.

## Demo fixture repositories (DEMO DATA)

`demo/<fixture>/history/NN-*/` holds commit snapshots and a `commit.json` each. `demo/build_fixture_repos.py` turns them into real git repositories with fixed authors, dates and LF line endings, so every build produces the same commit ids. The worker runs it at start when `HAUNTOPS_DEMO_DIR` and `HAUNTOPS_REPOS_ROOT` are set (Compose sets both). The worker tests check the head commit ids, so a non-deterministic build fails CI.
