# Kiroween submission: HauntOps

> This page describes HauntOps as it was submitted, and is kept as it was. HauntOps has grown since: for example, it now also reads Go, Java and JavaScript code, runs Node, Go and Java tests, and connects to GitLab and Azure DevOps. The [README](../README.md) and the [changelog](../CHANGELOG.md) describe the current version.

**Category:** Frankenstein.

**One line:** when production breaks, HauntOps investigates. It gathers evidence from logs, source code, commit history and the repository's own tests, ranks competing root-cause hypotheses, and writes a report where every claim points to a stored piece of evidence. It never changes production. External actions wait for a person to approve the exact text.

## Why it fits Frankenstein

HauntOps is one product built from four ecosystems that do not usually share a body:

| Part | Technology | Job |
|---|---|---|
| Web UI | Next.js 16, React 19, TypeScript, Tailwind, shadcn/ui | Onboarding, incident workspace, live timeline, approvals |
| API | ASP.NET Core (.NET 10), EF Core, SignalR | Accounts, project scoping, schema and migrations, job and event creation, approvals, audit |
| Worker | Python 3.12, LangGraph, Pydantic, Tree-sitter | The investigation: triage, logs, code, tests, hypotheses, report |
| Sandbox | Python HTTP service in a locked-down container | Runs the repository's own `dotnet test` or `pytest` with no network |
| Store | PostgreSQL 17 | Data, job queue (`FOR UPDATE SKIP LOCKED`), transactional outbox, event history, full-text search |

The parts are held together by JSON Schema contracts in `contracts/`. C# and Pydantic types are generated from them, and CI fails if the generated code is stale. Only PostgreSQL is installed, and Docker Compose runs it.

## Try it in about ten minutes

No accounts or keys are needed. Every piece of demo data is labelled DEMO DATA.

1. Start the stack with `./scripts/quickstart.sh` (Windows: `powershell -ExecutionPolicy Bypass -File scripts/smoke-compose.ps1`), as in the [README](../README.md#try-it-in-five-minutes), and open http://127.0.0.1:3000.
2. Click **Explore the demo**. No login credentials are needed.
3. Open **Incidents** and the seeded incident "Checkout returns HTTP 500 after latest deploy (DEMO DATA)". To create your own instead, choose the project "Sample e-commerce (DEMO DATA)" and set **When did it start?** to 2026-01-15 10:05 UTC (the window of the demo logs).
4. Click **Investigate**. The **Live investigation** tab shows each stage as it is written to the database. The test-runner stage builds and tests the demo repository twice, so the first run takes a few minutes.
5. Open the tabs:
   - **Evidence:** 54 grouped `order-service` errors, a log line that tries to instruct the AI (shown as data), a secret redacted as `[REDACTED:assignment]`, the stack frame mapped to `OrderMapper.ToShippingAddress`, the commit "Derive shipping region…", and "Tests fail at <commit> and pass at its parent".
   - **Root cause analysis:** ranked hypotheses with an investigative score (explicitly not a probability) and the critic's challenges.
   - **Report:** assembled only from stored records, with a Markdown download. It says no model wrote it.
6. In **Proposed actions**, click **Propose a Slack message**, read exactly what would be sent, and approve it. With no Slack integration configured it ends as "not executed: integration not configured", and the project's audit trail shows `action.not_executed`.
7. For a second language, repeat with "Inventory service (DEMO DATA)" (a Python repository) and a start time of 2026-02-06 14:30 UTC.

## How Kiro was used

HauntOps was built in **Kiro IDE**. Everything Kiro used is committed in [`.kiro/`](../.kiro), and the git history shows the order of work: one commit per task, with the task number in the message.

### Spec-driven development

The build started from one product specification (`HauntOps_Final_Kiro_Project_Specification.md`) that splits the work into 25 vertical slices. Each slice ends with the app runnable and tested. Commits `Task 1` to `Task 25` follow that plan in order.

The plan is broken down into seven area specs in `.kiro/specs/`, each with `requirements.md`, `design.md` and `tasks.md`: core platform, onboarding and discovery, investigation engine, evidence and reporting, integrations, approval and audit, and deployment. Each area's tasks file maps back to the global task numbers, so any requirement can be traced to the commit that built it. Requirements are written as checkable statements, for example "if an integration is not configured, record 'not executed: integration not configured'". The tests and the UI use the same wording.

After the main build, list-view problems were handled with a Kiro **bugfix spec** (`.kiro/specs/list-views-sorting-pagination/`, with `bugfix.md` instead of `requirements.md`). Kiro's bugfix workflow splits the fix into two kinds of tests:

- **Bug condition tests** encode the expected behaviour. They are written first, fail on the unfixed code, and are committed as skipped with the reason recorded.
- **Preservation tests** pin down behaviour that must not change: project isolation, DEMO DATA labels, and the loading, empty and error states.

Task 1 of that spec makes the agent stop and ask the maintainer what to do with unrelated uncommitted work before it touches any file. This kept the fix commits limited to their own changes. The spec is in progress: the test tasks are done and the fix tasks are open.

### Steering

The four steering files in `.kiro/steering/` are always included:

- `product.md`: principles and terminology.
- `architecture.md`: which service owns what.
- `coding-standards.md`: coding rules.
- `security.md`: untrusted input, secrets, scoping and egress.

Short, testable rules plus fixed vocabulary worked better than general guidance. For example:

- "Never call it a probability" is why every view and report says *investigative score*.
- "Never present demo data as live evidence" is why demo data carries a DEMO DATA label in every table, event, report and outgoing message.
- "Add a cross-project isolation test for each new endpoint" is why each new endpoint shipped with an isolation test.
- The ownership rules ("the worker never runs migrations", "web calls the API only") kept four ecosystems from drifting into each other.

### Agent hooks

- **`no-secrets-in-writes.json`** is an agent hook that runs after every file write by the agent (`PostToolUse` on `fs_write|str_replace|fs_append`). It re-checks the file for real secrets, unlabelled demo data, and fixture names or language-specific logic in the core workflow. While this README was being written, it flagged that the new screenshot section did not say the data was simulated, and a label was added.
- **`contracts-stale-check.json`** is a command hook that runs on `PostFileSave` for `contracts/*.json`. It runs `scripts/generate-contracts.ps1 -Check`, so a schema edit without regenerating the C# and Pydantic types is caught in the editor before CI catches it.

### Custom agents

`.kiro/agents/` holds five development agents: `backend-engineer`, `frontend-engineer`, `ai-engineer`, `qa-engineer` and `security-reviewer`. Each one has a narrow description, its own tool list, and the specs and docs it needs loaded as resources. Kiro IDE uses them as sub-agents for work in their area. The `security-reviewer` is read-only (`tools: ["read"]`). It reviews a change against a fixed checklist (authorization, secrets, untrusted input, outbound calls, approvals, labelling, egress) and must cite a file and line for every finding. These agents help build HauntOps. They are separate from HauntOps' own runtime investigation stages.

Hook and agent formats were checked against the kiro.dev documentation rather than guessed.

### Property-based testing, MCP and powers

- **Property-based testing:** the bugfix spec states its requirements as properties, for example "every matching record is reachable exactly once in a total order, for every sort key, direction and page size". These are tested with seeded random datasets in xUnit theories. The seeds are fixed and printed on failure, and no property-testing library was added. The paging property walks every page for every sort key and direction over 20 to 60 seeded incidents, including ties in the sort key.
- **MCP and Kiro powers:** not used. Everything the build needed (the file system, the shell, Docker and the GitHub CLI) was reachable through Kiro's built-in tools.

## What was verified

Checked on the development machine (Windows, Docker Desktop) at the end of the build:

| Check | Result |
|---|---|
| API integration tests (`dotnet test`, real PostgreSQL in Testcontainers) | 93 passed |
| Worker tests (`uv run pytest`) | 104 passed |
| Sandbox tests | 11 passed |
| Web lint, type check and production build | passed |
| Compose stack: all five services healthy | passed |
| Browser tests on a fresh clone of the repository, on a throwaway stack (`scripts/e2e-fresh-install.ps1`) | 13 passed |
| Backup and restore into a separate stack (`docs/operations.md`) | row counts identical, append-only audit trigger still active |
| Contracts and database schema export are current | passed |

GitHub Actions ([`.github/workflows/ci.yml`](../.github/workflows/ci.yml)) runs the automated checks on Ubuntu for every push to `main` and every pull request. Backup and restore is the exception and is checked by hand only. There are six jobs:

- contracts;
- API integration tests;
- worker tests;
- sandbox tests;
- web lint and build;
- the full Compose stack with the browser tests.

Recent runs: https://github.com/codzz/HauntOps/actions

## Honest limits

- **No recorded model runs yet.** Replay mode is the default and calls no model, but no runs have been recorded, so triage reports "Triage could not use a model" and lists the facts it can derive. The other stages do not use a model. Recording needs a model API key.
- **Integrations are tested against fake HTTP handlers only.** GitHub, Jira and Slack have not been called with real accounts yet. Those checks are listed as open tasks in the specs.
- **One browser test is timing-sensitive.** The list-filter keyboard test in `apps/web/e2e/controls.spec.ts` sometimes catches an earlier list request instead of the filtered one. It failed once in CI and passed on rerun.
- **Code analysis covers C#, TypeScript and Python.** Other languages are reported as unsupported limitations. Java, Go and GitLab are out of scope.
- **.NET 10, as named in the specification.** The API was built on .NET 9 first, because only that SDK was installed, and moved to .NET 10 once .NET 9 went out of support (see `docs/versions.md`).
- Security limits (in-memory rate limits, inline scripts allowed by the content security policy, secrets in environment variables) are listed in [security.md](security.md#known-limits).

## More detail

[operations.md](operations.md) (install, backup, upgrades, troubleshooting) · [security.md](security.md) (including what leaves the host) · [hypotheses.md](hypotheses.md) · [sandbox.md](sandbox.md) · [repositories.md](repositories.md) · [report.md](report.md) · [approvals.md](approvals.md) · [demo-video-script.md](demo-video-script.md)
