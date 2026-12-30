# Test sandbox

The test runner stage runs a repository's own tests at the suspect commit (the most recent commit that changed a symbol named by the stack frames) and at its parent. The comparison tells you whether that commit changed the tested behaviour. HauntOps writes no tests and changes no code.

## What runs

| Runner id | Command (fixed) | Selected when discovery finds | Runs in |
|---|---|---|---|
| `dotnet-test` | `dotnet test <test project> --nologo` | xUnit, NUnit or MSTest in a project file | repository root |
| `pytest` | `python3 -m pytest -q -rf -p no:cacheprovider [<dir>]` | pytest in `pyproject.toml`, `pytest.ini`, `conftest.py` or a requirements file | repository root |
| `jest` | `jest --ci --watchAll=false` | `jest` in a `package.json` | the `package.json` folder |
| `vitest` | `vitest run` | `vitest` in a `package.json` | the `package.json` folder |
| `mocha` | `mocha` | `mocha` in a `package.json` | the `package.json` folder |
| `go-test` | `go test -v -count=1 ./...` | `_test.go` files inside a `go.mod` module | the `go.mod` folder |
| `maven-test` | `mvn -o -B -fae test` | JUnit or TestNG in a `pom.xml` | the top-level `pom.xml` folder |
| `gradle-test` | `gradle test --offline --no-daemon --continue` | JUnit or TestNG in a `build.gradle(.kts)` | the `settings.gradle(.kts)` folder, or the build file's folder |

The worker sends a runner id and a repository-relative target; it can never send a command line. Frameworks with no runner (Cypress, Playwright and so on) are reported as "the sandbox has no runner for ...".

Tests run only when the code investigator has mapped a stack frame to code. HauntOps reads C#, Python, TypeScript, JavaScript, Go and Java source; stack traces in other languages leave the test stage with nothing to run.

The suspect and parent runs go one after the other, so two copies of the same tests never compete for a port or a temporary file.

## Full or light

There are two sandbox images. `HAUNTOPS_SANDBOX` in `.env` chooses one:

| `HAUNTOPS_SANDBOX` | Toolchains |
|---|---|
| not set, or empty: the full sandbox | .NET, Python, Node, Go and Java |
| `light` (from version 0.8.2 on) | .NET and Python |

After you change it, run `docker compose up -d --wait`. This replaces the sandbox, both with the published images and when you build from source. The two images have different names, so the one you no longer use stays on disk until you remove it.

The isolation, the limits and the .NET and Python packages are the same in both. When a project needs a toolchain that is not in the image, the sandbox refuses the run at once: "This sandbox has no Java. Tests for Java projects need the full sandbox: see docs/sandbox.md." The investigation continues without tests. The report gives this reason under its limitations and shows the runs as `Rejected`. They are no evidence for or against a commit.

[images.md](images.md#choose-the-sandbox) compares the download sizes.

## Dependencies without network

The sandbox cannot download anything at run time. Each toolchain's dependencies are cached in the image while it is built, and at run time those caches are read-only. A dependency outside them is named in the run's limitations.

| Toolchain | How a repository's dependencies are found | Cached in the image (`services/sandbox/warm/`) |
|---|---|---|
| .NET | `dotnet restore` with all NuGet sources cleared | `Warm.csproj`: Microsoft.NET.Test.Sdk 17.12.0, 17.14.2 and 18.13.0; xUnit 2.9.2 and 2.9.3 (runner 2.8.2 and 3.1.5); NUnit 3.14.0 and 4.6.1 (adapter 5.2.0 and 6.4.0, analyzers 3.10.0 and 4.16.0); MSTest 3.11.1 and 4.5.3; coverlet.collector 10.1.1; and the .NET 8, 9 and 10 reference packs |
| Python | `pip install --no-index` from the wheelhouse, for `requirements*.txt` (root and target folder) and `pyproject.toml` (dependencies plus the `test`, `tests`, `testing` and `dev` groups) | `python-requirements.txt`: pytest, pytest-asyncio, pytest-mock, pytest-cov, hypothesis, requests, httpx, respx, responses, pydantic, fastapi, starlette, flask, django, sqlalchemy, attrs, python-dateutil, pyyaml, freezegun, anyio, and their dependencies |
| Node | `npm ci --offline --ignore-scripts` (or `npm install` without a `package-lock.json`) from the npm cache. Each run gets its own copy of the cache's index, because npm finds nothing in a cache it cannot write to; the package contents are linked and stay read-only. A committed `node_modules` is used as is | `node/package.json`: the latest jest, ts-jest, babel-jest, Babel presets, typescript, vitest, mocha, chai, sinon, supertest and their type packages; `node-old/`: jest 29 and vitest 3 |
| Go | the repository's `vendor/` folder, else the module cache (`GOPROXY=off`); a `go.work` workspace is left in workspace mode | `go/go.mod`: testify v1.10.0 and go-cmp v0.7.0 |
| Maven | `-o` with `/opt/m2` as a read-only tail of a per-run repository | `maven/`: junit-jupiter 5.11.4, junit 4.13.2, TestNG 7.10.2 and 7.12.0, assertj 3.27.3, mockito 5.15.2, Maven's default plugin versions and surefire 3.5.2, compiler 3.13.0, resources 3.3.1 |
| Gradle | `--offline` with `/opt/gradle-ro` as `GRADLE_RO_DEP_CACHE` | `gradle/build.gradle`: the same test libraries, including both TestNG versions, and the JUnit platform launcher |

What happens when something is missing:

- **Python:** packages are installed one by one, so the rest still install. When the requested version is missing but another is cached, the cached one is used, and the limitation names both. Missing packages are listed.
- **Node:** if the offline install fails, the tests run with the image's own Jest, Vitest or Mocha (`/opt/node-tools`). Tests that import other packages then fail. The limitation names the packages missing from the cache, or quotes npm's error when it names none. ES-module tests cannot use the fallback tools' packages.
- **.NET:** a package reference such as `Version="4.3.2"` means "4.3.2 or later" to NuGet. If that version is not cached, restore uses the next higher cached one, and the limitation names both. So a project that asks for an older version than the cached ones runs, with a newer package than it asked for. This can cross a major version: xUnit 1 or NUnit 2 references get a later major, and their tests may not compile. The build stops, and the limitation names the package, when the project asks for a version newer than every cached one, an exact version (`[4.3.2]`) that is not cached, a floating version (`4.*`), or a package that is not cached at all. xUnit v3 and NUnit 5 are not cached.
- **Go, Maven and Gradle:** the exact version must be cached; there is no fallback to another one. Otherwise the build stops, and the limitation names the missing module or artifact.

To support another stack, add it to the warm files and rebuild the image (`docker compose build sandbox`).

Not followed: Yarn, pnpm and Bun lock files (npm installs from `package.json` without them, and says so); package install scripts (`--ignore-scripts`); the repository's `mvnw` and `gradlew` (they download a build tool, so the image's Maven 3.9 and Gradle 8.14 run instead, and the run says so). A `go.mod` that needs a newer Go than the image's 1.26 cannot build; the limitation says which version it needs.

## Isolation

The sandbox is its own container (`services/sandbox`), defined in `docker-compose.yml`:

- **Network:** only on the `sandbox-isolated` network, with no published ports. The network is `internal: true`, so it has no route to the internet, and uses the gateway mode `isolated`, so the Docker host has no address on it and its services cannot be reached. This needs Docker Engine 28 or later ([Sandbox network](operations.md#sandbox-network)). The only other container on the network is the worker, which listens on no port.
- **No credentials:** nothing is mounted and no secrets are set. The worker sends a `git archive` of one commit, not the repository.
- **Container:** read-only image, all Linux capabilities dropped, `no-new-privileges`, non-root user, at most 4 GB memory and 2 CPUs, 1,024 processes.
- **Scratch space:** `/work` (2 GB) and `/tmp` (1 GB) are tmpfs mounts. Each run unpacks into its own directory and has its own home folder (package installs, Go build cache, Maven and Gradle caches, npm cache index and logs), which is deleted afterwards.
- **Archive checks:** at most 50 MB compressed, 300 MB and 20,000 files unpacked. Absolute paths, `..`, links and special files are rejected.
- **Limits per run:** a 240-second wall-clock timeout (`SANDBOX_RUN_TIMEOUT_SECONDS`; to change it, add it to the sandbox service's `environment` in the Compose file) covers installing dependencies and running the tests. After it, the whole process group is killed. 2 MB of output is kept: the first 1.5 MB and the last 512 KB, because result summaries come at the end. Java build tools get `-Xmx768m`.
- **.NET versions:** the image has the .NET 10 SDK and runtime only. Projects that target `net8.0` or `net9.0` still build, because their reference packs are in the image, and their tests run on the .NET 10 runtime (`DOTNET_ROLL_FORWARD=Major`). Both versions are out of support, so a test that depends on behaviour specific to them may differ.
- **Image size:** the full image is about 2.9 GB unpacked and 1.1 GB to download, because it holds six toolchains and their caches. The light image is about 1.5 GB unpacked and 580 MB to download. Docker Desktop can show about 4 GB and 2.1 GB, because it counts both.

## Running several at once

`SANDBOX_MAX_CONCURRENT` (in `.env`, default 1, allowed 1 to 8) is how many runs execute at the same time. Further requests wait up to 5 minutes, then are rejected as busy. The 240-second limit starts when a run gets its slot, not while it waits. Several workers (`docker compose up --scale worker=2`) share one sandbox.

Before you raise it, know what concurrent runs share. Each run has its own folder, home, caches and environment, but all runs execute as the same user in the same container:

- **Ports and `/tmp`.** Tests from two repositories that bind the same fixed port, or write the same fixed path under `/tmp`, can make each other fail. Java gets a temporary folder per run; other tools follow `TMPDIR`, which is per run, unless the tests hard-code `/tmp`.
- **Untrusted code.** A repository's tests run with the sandbox user's rights, so a hostile test could read or disturb another run that is executing at that moment. Nothing a run leaves behind reaches a later run: whenever no run is active, the sandbox kills every leftover process of its user (including ones that escaped the run's process group with `setsid` or keep forking) and empties `/tmp`, `/dev/shm`, `/dev/mqueue` and the work folder. The server cannot be attached to by a test (it is marked not dumpable). Because the sweep kills every process of the sandbox user, a `docker compose exec sandbox` shell open at that moment ends too. With the default of 1 that happens after every run. With a higher setting it happens once the sandbox is idle, so a process escaped from one run can live while other runs execute.

Keep the default if the sandbox runs tests from repositories you do not trust. A Java or Node run can use about 1.5 GB of memory, so when you raise it, raise the sandbox's `mem_limit` and `cpus` in `docker-compose.yml` as well.

## Records

Every execution is stored in `test_runs` (commit, role, runner, target, status, counts, failed test names, redacted output tail), including runs where the sandbox could not be reached (`Unreachable`) or refused the request (`Rejected`). `GET /api/v1/investigations/{id}/test-runs` lists them for project members. The stage's evidence is one `Reproduction` item:

| Outcome | Reliability | Meaning |
|---|---|---|
| fails at the suspect, passes at the parent | 0.95 | The suspect commit changed the tested behaviour. This supports, but does not prove, that it caused the incident. |
| fails at both | 0.80 | Not counted, unless a failed test at the parent raised the incident's own error. Then it counts against the suspect commit with this value. See [hypotheses.md](hypotheses.md#tests-that-fail-at-the-commit-and-at-its-parent). |
| passes at both | 0.70 | The existing tests do not cover the failure. |

A run whose tool printed no result summary (a build failure, a suite that could not load, zero tests) has no counts and the status `error`, even when the tool exited with 0. It is never read as "passed".

## Turning it off

Set `HAUNTOPS_SANDBOX_URL=` (empty) in `.env`. The stage then reports "Not executed: HAUNTOPS_SANDBOX_URL is not set" and nothing runs. You can also remove the `sandbox` service from the Compose file.

## Approvals

Running tests in the sandbox has no effect outside it, so it needs no approval. Actions that reach external systems (Jira, Slack) need a recorded approval first.

## Known limits

- **Checked only against small test projects.** Each runner is tested inside the image, with no network, on a small project. None has been tried on a large real repository yet.
- Kotlin, Scala, Groovy, F# and Visual Basic sources are not read, so their stack traces do not lead to a test run.
