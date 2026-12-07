# Phase 4: Test sandbox runners Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** The sandbox runs Node (Jest, Vitest, Mocha), Go and Java (Maven, Gradle) tests, installs Python test dependencies from an offline package set, and runs several jobs at once. The worker can now reach Go, Java and plain JavaScript code from a stack trace, so those tests actually get run.

**Architecture:** The sandbox keeps one allowlist of runner ids that map to fixed commands. Each runner has three parts: an offline dependency step, a command, and a result parser. Each toolchain's dependencies are pre-cached in the image at build time, while the build still has network access. At run time the container has no network and the caches are read-only. A per-run home directory holds anything a tool must write. On the worker, new detectors (Go, Java), new analyzers (Go, Java, JavaScript) and a runner map turn discovery results into run plans.

**Tech Stack:** Python 3 standard library (sandbox); Node 22, Go 1.25, OpenJDK 21, Maven 3.9 and Gradle 8.14 in the sandbox image; tree-sitter-go and tree-sitter-java in the worker.

**Spec:** `docs/superpowers/plans/2026-12-06-roadmap.md` (Phase 4 row and "What each later plan must settle first"), `docs/sandbox.md`.

## Global Constraints

- The sandbox has no network at run time. Nothing may be downloaded during a run. A dependency outside the pre-cached sets becomes a limitation that names it.
- Callers never send a command line: the request carries a runner id from the allowlist and a repository-relative target (existing `_TARGET` rule).
- Repository wrappers (`gradlew`, `mvnw`) are never run, because they download a build tool. The image's Maven and Gradle are used instead, and a limitation says so when a wrapper exists.
- Package install scripts (npm `--ignore-scripts`) are not run.
- Concurrency: `SANDBOX_MAX_CONCURRENT`, default 2, allowed 1 to 8. Out-of-range or non-integer values fall back to 2 with a startup log line. Each run gets its own working directory and home.
- The run timeout covers dependency installation and the tests together (240 s by default).
- Pre-cached sets, listed in docs/sandbox.md and in the image's warm files:
  - Python (wheelhouse `/opt/wheels`): pytest, pytest-asyncio, pytest-mock, pytest-cov, hypothesis, requests, httpx, respx, responses, pydantic, fastapi, starlette, flask, django, sqlalchemy, attrs, python-dateutil, pyyaml, freezegun, anyio.
  - Node (npm cache `/opt/npm-cache`, toolbox `/opt/node-tools`): jest, ts-jest, babel-jest, @babel/core, @babel/preset-env, @babel/preset-typescript, typescript, vitest, mocha, chai, sinon, supertest, @types/jest, @types/node, @types/mocha, @types/chai.
  - Go (module cache `/opt/gomod`): github.com/stretchr/testify, github.com/google/go-cmp.
  - Java (Maven repository `/opt/m2`, Gradle read-only cache `/opt/gradle-ro`): junit-jupiter 5, junit 4.13.2, assertj, mockito, Maven's default and current surefire/compiler/resources plugins, and Gradle's java plugin test dependencies.
- Docs per phase: docs/sandbox.md, CHANGELOG, gaps.md, README feature list and test counts.

## Review Focus

1. Two runs at the same time must not share a home directory, package cache writes or environment. A third run waits up to `QUEUE_WAIT_SECONDS`, then is rejected as busy.
2. A repository whose dependencies are not in the offline set: the run still reports a clear status (`error`, or the tests that could run), plus a limitation that names the missing packages. It never ends as an unexplained failure.
3. Result parsing: an empty or truncated output, a build failure, and a suite that ran no tests all give `tests: null`, never zero counts that read as "all passed".
4. Java stack frames carry only a file name. The analyzer builds the path from the class's package, so `com/shop/Orders.java` matches `src/main/java/com/shop/Orders.java` and not another `Orders.java`.
5. Maven and Gradle multi-module repositories run from the top-level build file, not from every module.

---

### Task 1: Sandbox concurrency and per-runner structure

**Files:** Modify `services/sandbox/sandbox.py`; Test `services/sandbox/tests/test_sandbox.py`.

**Interfaces:** Produces `max_concurrent(env: Mapping[str,str]) -> int`. `Runner` is a frozen dataclass with `id`, `prepare(workdir, target, env, deadline) -> list[str]` (returns limitations), `argv(target) -> list[str]`, `cwd(workdir, target) -> Path`, `parse(output) -> tuple[counts|None, failed]` and `limitation: str`. `RUNNERS: dict[str, Runner]`.

- [ ] Test: `max_concurrent({"SANDBOX_MAX_CONCURRENT": "3"}) == 3`; `"0"`, `"9"`, `"x"` and a missing value each give 2.
- [ ] Test: two runs at once both finish, with different workdirs. Use a pytest project that sleeps 1 s and run two threads; the total time is under twice one run.
- [ ] Implement: the semaphore is sized from `max_concurrent`. Move the dotnet and pytest runners into `Runner` objects, with no change in behaviour. The existing tests stay green.
- [ ] Commit `feat: the sandbox runs several jobs at once`.

### Task 2: Python dependencies from the offline wheelhouse

**Files:** Modify `services/sandbox/sandbox.py`; add `services/sandbox/warm/python-requirements.txt`; Test `test_sandbox.py`.

**Interfaces:** `python_specs(workdir, target) -> list[str]` collects specs from `requirements*.txt` (at the root and in the target directory) and from `pyproject.toml` (`[project].dependencies`; the `optional-dependencies` and `dependency-groups` named test, tests, testing or dev). It skips blank lines, comments, options and `-e`, de-duplicates by name, and keeps at most 200 specs. `install_python(specs, site_dir, wheelhouse, deadline) -> list[str]` returns limitations.

- [ ] Test: `python_specs` on a fixture with `requirements.txt` (`requests==2.20.0`, `# c`, `-e .`, `flask>=2`) and a pyproject with dependencies `["pydantic>=2"]` and dependency group `dev = ["pytest-mock"]` gives `["requests==2.20.0", "flask>=2", "pydantic>=2", "pytest-mock"]`.
- [ ] Test, using a fake pip injected as a callable: everything installs → no limitation. Then a pinned version is missing, the spec is retried by bare name and succeeds → the limitation names "requests (pinned 2.20.0)". Then a name is missing entirely → the limitation names it.
- [ ] Implement: run `pip install --no-index --find-links /opt/wheels --target <home>/site <specs>` (with `PIP_BREAK_SYSTEM_PACKAGES=1`). If that fails, install one spec at a time, then the bare name. The tests run with `PYTHONPATH=<home>/site:<workdir>:<workdir>/src`. Without a wheelhouse (a host run), skip the step with no limitation.
- [ ] Commit `feat: the sandbox installs Python test dependencies from an offline set`.

### Task 3: Node runners (jest, vitest, mocha)

**Files:** `sandbox.py`, add `services/sandbox/warm/node/package.json`, tests.

- [ ] Test parsers:
  - Jest: `"Tests:       1 failed, 1 skipped, 2 passed, 4 total"` gives `{failed:1, passed:2, skipped:1, total:4}`; failed names come from `● Suite › name` lines. `● Test suite failed to run` alone gives `None`.
  - Vitest: `"      Tests  1 failed | 2 passed | 1 skipped (4)"`; failed names come from `FAIL  file > suite > name` lines.
  - Mocha: `"  2 passing (5ms)\n  1 failing\n  1 pending"` gives `{passed:2, failed:1, skipped:1, total:4}`.
  - Output with no summary gives `None`.
- [ ] Test `node_prepare` with a fake npm: without `node_modules` it runs `npm ci --offline --ignore-scripts` when `package-lock.json` exists, else `npm install --offline --ignore-scripts --no-package-lock`. If install fails, the run falls back to the toolbox (`/opt/node-tools/node_modules/.bin`) and adds a limitation with the first npm error line. An archived `node_modules` is used as is.
- [ ] Real-run tests, skipped unless `node` and the toolbox exist (they run inside the image in CI): a tiny Jest project with one passing and one failing test gives `failed`.
- [ ] Commit `feat: the sandbox runs Jest, Vitest and Mocha tests`.

### Task 4: Go runner

- [ ] Test parser: `--- PASS: TestA`, `--- FAIL: TestB (0.00s)`, `    --- SKIP: TestC/sub` give `{passed:1, failed:1, skipped:1, total:3}` with failed `["TestB"]`. `FAIL\tex/pkg [build failed]` with no test lines gives `None`, plus a limitation that 1 package failed to build.
- [ ] Implement `go-test`: `go test -v -count=1 ./...` in the target directory. Environment: `GOPROXY=off`, `GOSUMDB=off`, `GOTOOLCHAIN=local`, `GOFLAGS=-mod=vendor` when `vendor/modules.txt` exists (else `-mod=mod`), `GOMODCACHE=/opt/gomod`, and `GOCACHE` and `GOPATH` under the run's home.
- [ ] A real-run test, skipped without `go`.
- [ ] Commit `feat: the sandbox runs Go tests`.

### Task 5: Java runners (maven-test, gradle-test)

- [ ] Test parsers:
  - Maven: the aggregate lines `Tests run: 3, Failures: 1, Errors: 1, Skipped: 0` (lines with `Time elapsed` are per class and are ignored; aggregates are summed across modules) give `{failed:2, passed:1, skipped:0, total:3}`. Failed names come from `[ERROR]   CalcTest.adds:12 …`.
  - Gradle: the init script's `HAUNTOPS-SUMMARY tests=3 passed=2 failed=1 skipped=0` lines are summed; failed names come from `CalcTest > adds() FAILED`.
  - `BUILD FAILURE` with no summary gives `None`.
- [ ] Implement `maven-test`: `mvn -o -B -Dstyle.color=never -Dmaven.repo.local=<home>/m2 -Dmaven.repo.local.tail=/opt/m2 test`, with `MAVEN_OPTS=-Xmx768m`. Implement `gradle-test`: `gradle test --offline --no-daemon --console=plain -I /opt/hauntops/init.gradle`, with `GRADLE_USER_HOME=<home>/gradle`, `GRADLE_RO_DEP_CACHE=/opt/gradle-ro` and `-Dorg.gradle.jvmargs=-Xmx768m`. A wrapper in the repository gives a limitation.
- [ ] Real-run tests, skipped without `mvn` or `gradle`.
- [ ] Commit `feat: the sandbox runs Maven and Gradle tests`.

### Task 6: Image, compose and CI

- [ ] Dockerfile: Node 22 and Go 1.25 from their official tarballs, each checked against its published SHA-256. openjdk-21-jdk-headless and maven from apt; Gradle 8.14.3 from its distribution zip, checked against its SHA-256. Add python3-pip. Warm steps fill `/opt/wheels`, `/opt/npm-cache` + `/opt/node-tools`, `/opt/gomod`, `/opt/m2` and `/opt/gradle-ro`, all left read-only. Copy `init.gradle`.
- [ ] Compose: `mem_limit: 4g`, `pids_limit: 1024`, tmpfs `/work` 2g and `/tmp` 1g, `SANDBOX_MAX_CONCURRENT: ${SANDBOX_MAX_CONCURRENT:-2}`; `.env.example` documents it.
- [ ] CI: a `sandbox-image` job builds the image and runs `python3 -m pytest /app/tests` inside it with `--network none --read-only` and the same tmpfs mounts, so every real-run test runs offline.
- [ ] Check locally: build the image and run the tests inside it. All real-run tests pass.
- [ ] Commit `build: sandbox image with Node, Go and Java toolchains and offline caches`.

### Task 7: Worker: contract, runner map, detectors, analyzers, parallel runs

**Files:**
- `contracts/sandbox-run-request.schema.json`: the runner enum gains jest, vitest, mocha, go-test, maven-test and gradle-test. Regenerate the contracts.
- `languages/go.py` (`GoDetector`) and `languages/java.py` (`JavaDetector`), registered in `languages/__init__.py`.
- `languages/runners.py`: `runner_for(framework, source_path) -> str | None`.
- `analyzers/treesitter.py` (`GoAnalyzer`, `JavaAnalyzer`, `JavaScriptAnalyzer`), registered in the analyzers package.
- `pyproject.toml`: tree-sitter-go and tree-sitter-java.
- `agents/test_runner.py`: the suspect and parent sandbox runs go at the same time, in a 2-thread pool. Archives are still fetched one after the other, and records are stored in role order.

- [ ] Detector tests:
  - A `go.mod` (`module example.com/shop`) with `cart/cart_test.go` gives the test framework "go test" (language Go, detected by go.mod) and the module "example.com/shop".
  - A `pom.xml` with junit-jupiter gives "JUnit" (detected by pom.xml, build tool Maven).
  - A `build.gradle.kts` with `testImplementation("org.junit.jupiter:junit-jupiter")` gives "JUnit" (build tool Gradle).
  - A pom with `<!DOCTYPE` or `<!ENTITY` is not parsed and adds a limitation.
- [ ] Runner-map tests: Jest at `web/package.json` gives jest on `web`. "go test" at `go.mod` gives go-test on `""`. JUnit at `pom.xml` plus `core/pom.xml` gives one maven-test run on `""`. JUnit at `build.gradle` gives gradle-test on the directory that holds `settings.gradle(.kts)`, else the build file's directory.
- [ ] Analyzer tests:
  - Go symbols: `func Add`, `func (s *Server) Handle`, `type Cart struct` give the qualified names `cart.Add`, `cart.Server.Handle` and `cart.Cart`.
  - A Go frame `main.(*Server).handle(...)\n\t/app/server.go:42 +0x1d` gives path `/app/server.go`, line 42, symbol `main.Server.handle`.
  - Java symbols carry the package.
  - A Java frame `at com.shop.Orders$Line.total(Orders.java:42)` gives path `com/shop/Orders.java`, line 42, symbol `com.shop.Orders.Line.total`. `(Native Method)` gives path None.
  - A JavaScript frame `at createOrder (/app/src/orders.js:42:13)` gives JavaScript, line 42.
- [ ] test_runner test: a fake sandbox that waits 0.5 s per run. Both runs finish in under 0.9 s, and the stored order is suspect, then parent.
- [ ] Commit `feat: the worker runs Go, Java and JavaScript tests in the sandbox`.

### Task 8: Docs

- [ ] docs/sandbox.md: the runner table, the pre-cached sets, concurrency, the new limits, and what is not done.
- [ ] CHANGELOG, gaps.md (the sandbox row is Fixed in Phase 4), README features and counts, AGENT.md if it lists the runners.
- [ ] Commit `docs: sandbox runners and offline dependency sets`.

## Not done in this phase (stated in docs)

- Yarn, pnpm and Bun lock files are not followed: npm installs from package.json without the lock.
- Kotlin, Scala and Groovy code analysis.
- Dependencies outside the pre-cached sets. Operators can add to the warm files and rebuild the image.
- Nothing has been checked against real repositories other than the fixtures.
