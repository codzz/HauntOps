# Project onboarding and discovery: design

- Repository adapters (`services/ai-worker/hauntops_worker/repos/`): one `Repository` protocol (file tree, file contents, commits, diffs at a ref) with `local_git` (demo fixtures) and `github` implementations. GitHub reads one tarball per commit and follows the redirect only to `codeload.github.com`, without the token. See `docs/repositories.md`.
- Fixture repositories: `demo/build_fixture_repos.py` replays `demo/*/history/*` snapshots into git repositories with fixed authors and dates, so commit hashes are the same on every machine.
- Discovery queue: `project_discovery_records` (its own table, because investigation jobs require an investigation). The API inserts a record; the worker claims it with `FOR UPDATE SKIP LOCKED` and stores the result JSON.
- Detectors (`languages/`): file-extension counts plus ecosystem detectors for .NET, Node and Python that cite the manifest they read.
- Analyzers (`analyzers/`): Tree-sitter for C# and TypeScript, Python `ast` for Python, behind the analyzer contract in `contracts/`. A symbol index maps stack frames to symbols by file and line, then by qualified name, then by name only (marked weak).
- Credentials: the worker decrypts the GitHub token with `HAUNTOPS_ENCRYPTION_KEY` (same AES-GCM format and test vector as the API).
- Web: `projects/new` is a five-step wizard; the project page shows the discovery card with each finding's source file.

## Tests
- Worker: `test_discovery.py`, `test_analyzers.py`, `test_github.py` (fake transport, redirect and token handling).
- API: `DiscoveryTests.cs` (queueing, isolation).
- E2E: discovery of a demo repository; the setup wizard.
