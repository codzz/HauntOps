# Repositories and project discovery

A project can point at one repository. Discovery reads the head of the project's default branch and records what the files show: languages, frameworks, build tools, test frameworks, dependency manifests, entry points and modules. Every detection names the file and rule that produced it. The result follows `contracts/discovery-result.schema.json`.

## Repository kinds

| Kind | Set by | Readable today |
|---|---|---|
| `GitHub` | a `https://github.com/...` URL on project creation | Not yet. Discovery fails with "the GitHub integration is not set up on this installation". |
| `Unsupported` | any other http(s) URL | No. Discovery fails and says the host is not supported. |
| `Local` | the demo profile seeder only (`local:<name>`) | Yes, from `HAUNTOPS_REPOS_ROOT` on the worker. |
| `None` | no URL | Discovery is not offered. |

Users cannot set a `local:` reference through the API, so a project cannot point the worker at arbitrary folders.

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

## Demo fixture repositories (DEMO DATA)

`demo/<fixture>/history/NN-*/` holds commit snapshots and a `commit.json` each. `demo/build_fixture_repos.py` turns them into real git repositories with fixed authors, dates and LF line endings, so every build produces the same commit ids. The worker runs it at start when `HAUNTOPS_DEMO_DIR` and `HAUNTOPS_REPOS_ROOT` are set (Compose sets both). The worker tests check the head commit ids, so a non-deterministic build fails CI.
