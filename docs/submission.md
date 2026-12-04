# Kiroween submission: HauntOps

**Category:** Frankenstein.

**One line:** when production breaks, HauntOps investigates. It gathers evidence from logs, source code, commit history and the repository's own tests, ranks competing root-cause hypotheses, and writes a report where every claim points to a stored piece of evidence. It never changes production. External actions wait for a person to approve the exact text.

## Why it fits Frankenstein

HauntOps is one product built from four ecosystems that do not usually share a body:

| Part | Technology | Job |
|---|---|---|
| Web UI | Next.js 16, React 19, TypeScript, Tailwind, shadcn/ui | Onboarding, incident workspace, live timeline, approvals |
| API | ASP.NET Core (.NET 9), EF Core, SignalR | Accounts, project scoping, schema and migrations, job and event creation, approvals, audit |
| Worker | Python 3.12, LangGraph, Pydantic, Tree-sitter | The investigation: triage, logs, code, tests, hypotheses, report |
| Sandbox | Python HTTP service in a locked-down container | Runs the repository's own `dotnet test` or `pytest` with no network |
| Store | PostgreSQL 17 | Data, job queue (`FOR UPDATE SKIP LOCKED`), transactional outbox, event history, full-text search |

The parts are held together by JSON Schema contracts in `contracts/`. C# and Pydantic types are generated from them, and CI fails if the generated code is stale. Only PostgreSQL is installed, and Docker Compose runs it.

## Try it in about ten minutes

No accounts or keys are needed. Every piece of demo data is labelled DEMO DATA.

1. Install as in the [README](../README.md#quick-start) and open http://127.0.0.1:3000.
2. Click **Explore the demo**.
3. Open **Incidents → Create incident**. Choose the project "Sample e-commerce (DEMO DATA)", give it a title and description, and set **When did it start?** to 2026-01-15 10:05 UTC (the window of the demo logs).
4. Click **Investigate**. The **Live investigation** tab shows each stage as it is written to the database. The test-runner stage builds and tests the demo repository twice, so the first run takes a few minutes.
5. Open the tabs:
   - **Evidence:** 54 grouped `order-service` errors, a log line that tries to instruct the AI (shown as data), a secret redacted as `[REDACTED:assignment]`, the stack frame mapped to `OrderMapper.ToShippingAddress`, the commit "Derive shipping region…", and "Tests fail at <commit> and pass at its parent".
   - **Root cause analysis:** ranked hypotheses with an investigative score (explicitly not a probability) and the critic's challenges.
   - **Report:** assembled only from stored records, with a Markdown download. It says no model wrote it.
6. In **Proposed actions**, click **Propose a Slack message**, read exactly what would be sent, and approve it. With no Slack integration configured it ends as "not executed: integration not configured", and the project's audit trail shows `action.not_executed`.
7. For a second language, repeat with "Inventory service (DEMO DATA)" (a Python repository) and a start time of 2026-02-06 14:30 UTC.

## How Kiro was used

Everything Kiro used is committed in `.kiro/`:

- **Steering** (`.kiro/steering/`): product principles (evidence before conclusions, honest uncertainty, labelled demo data), architecture ownership rules, coding standards and security rules. Kiro applied them to every change.
- **Specs** (`.kiro/specs/`): seven areas, each with requirements, design and tasks: core platform, onboarding and discovery, investigation engine, evidence and reporting, integrations, approval and audit, deployment. The build followed a 25-task plan, one vertical slice and one commit per task, with the app runnable after each.
- **Development agents** (`.kiro/agents/`): backend, frontend, AI, QA and a read-only security reviewer. Each has its own tools, command deny-list and the specs and docs it needs. These are development assistants, separate from HauntOps' runtime investigation stages.
- **Hooks** (`.kiro/hooks/`): after every file write, an agent hook re-checks for real secrets, unlabelled demo data and fixture names in the core workflow. When a contract schema is saved, a command hook checks that the generated code is still current.

Hook and agent formats were checked against the kiro.dev documentation rather than guessed.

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

## Honest limits

- **No recorded model runs yet.** Replay mode is the default and sends nothing anywhere, but no runs have been recorded, so triage reports "Triage could not use a model" and lists the facts it can derive. The other stages do not use a model. Recording needs a model API key.
- **Integrations are tested against fake HTTP handlers only.** GitHub, Jira and Slack have not been called with real accounts yet. Those checks are listed as open tasks in the specs.
- **CI has not run on GitHub yet.** The workflow is in `.github/workflows/ci.yml`.
- **Code analysis covers C#, TypeScript and Python.** Other languages are reported as unsupported limitations. Java, Go and GitLab are out of scope.
- **.NET 9 instead of the .NET 10 named in the specification**, because only the .NET 9 SDK was available (see `docs/versions.md`).
- Security limits (in-memory rate limits, inline scripts allowed by the content security policy, secrets in environment variables) are listed in [security.md](security.md#known-limits).

## More detail

[operations.md](operations.md) (install, backup, upgrades, troubleshooting) · [security.md](security.md) (including what leaves the host) · [hypotheses.md](hypotheses.md) · [sandbox.md](sandbox.md) · [repositories.md](repositories.md) · [report.md](report.md) · [approvals.md](approvals.md) · [demo-video-script.md](demo-video-script.md)
