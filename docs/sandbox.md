# Test sandbox

The test runner stage runs a repository's own tests at the suspect commit (the most recent commit that changed a symbol named by the stack frames) and at its parent. The comparison tells you whether that commit changed the tested behaviour. HauntOps writes no tests and changes no code.

## What runs

| Runner id | Command (fixed) | Selected when discovery finds |
|---|---|---|
| `dotnet-test` | `dotnet test <test project> --nologo` | xUnit, NUnit or MSTest in a project file |
| `pytest` | `python3 -m pytest -q -rf -p no:cacheprovider [<dir>]` | pytest in `pyproject.toml`, `pytest.ini` or `conftest.py` |

The worker sends a runner id and a repository-relative target; it can never send a command line. Other test frameworks (Jest, Vitest and so on) are reported as "the sandbox has no runner for ...".

## Isolation

The sandbox is its own container (`services/sandbox`), defined in `docker-compose.yml`:

- **Network:** only on the `sandbox` network, which is `internal: true`. It has no route to the internet or the host, and no published ports. Only the worker can reach it.
- **No credentials:** nothing is mounted and no secrets are set. The worker sends a `git archive` of one commit, not the repository.
- **Container:** read-only image, all Linux capabilities dropped, `no-new-privileges`, non-root user, 2 GB memory, 2 CPUs, 512 processes.
- **Scratch space:** `/work` and `/tmp` are size-limited tmpfs mounts. Each run unpacks into its own directory, which is deleted afterwards.
- **Archive checks:** at most 50 MB compressed, 300 MB and 20,000 files unpacked. Absolute paths, `..`, links and special files are rejected.
- **Limits per run:** one run at a time, 240-second wall-clock timeout (`SANDBOX_RUN_TIMEOUT_SECONDS`) after which the whole process group is killed, 2 MB of output kept. Disk use is capped by the tmpfs sizes.
- **Dependencies:** NuGet sources are cleared, so `dotnet test` can only use packages pre-restored into the image from `services/sandbox/warm/Warm.csproj`. Python has the standard library and pytest only. Add packages there to support other test stacks.
- **.NET versions:** the image has the .NET 10 SDK and runtime only. Projects that target `net8.0` or `net9.0` still build, because their reference packs are in the image, and their tests run on the .NET 10 runtime (`DOTNET_ROLL_FORWARD=Major`). Both versions are out of support, so a test that depends on behaviour specific to them may differ.

## Records

Every execution is stored in `test_runs` (commit, role, runner, target, status, counts, failed test names, redacted output tail), including runs where the sandbox could not be reached (`Unreachable`). `GET /api/v1/investigations/{id}/test-runs` lists them for project members. The stage's evidence is one `Reproduction` item:

| Outcome | Reliability | Meaning |
|---|---|---|
| fails at the suspect, passes at the parent | 0.95 | The suspect commit changed the tested behaviour. This supports, but does not prove, that it caused the incident. |
| fails at both | 0.80 | The failures predate the suspect commit. |
| passes at both | 0.70 | The existing tests do not cover the failure. |

## Turning it off

Set `HAUNTOPS_SANDBOX_URL=` (empty) in `.env`. The stage then reports "Not executed: HAUNTOPS_SANDBOX_URL is not set" and nothing runs. You can also remove the `sandbox` service from the Compose file.

## Approvals

Running tests in the sandbox has no effect outside it, so it needs no approval. Actions that reach external systems (Jira, Slack) need a recorded approval first.
