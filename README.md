<p align="center"><img src="docs/assets/hauntops-illustration.jpg" alt="HauntOps" width="160"></p>

# HauntOps

**When production breaks, AI hunts down the ghost.**

HauntOps is an open-source, self-hostable AI incident investigation platform. You submit an incident, and it gathers evidence from logs and source code, ranks competing root-cause hypotheses, and produces a report where every claim points back to evidence. It never changes production, and external actions need human approval.

Built for the Kiroween hackathon, **Frankenstein** category.

## Why "Frankenstein"

HauntOps is stitched together from parts that don't normally belong in one body:

| Part | Role |
|---|---|
| Next.js / React / TypeScript | Web UI |
| ASP.NET Core (.NET) | API, auth, schema owner, SignalR |
| Python + LangGraph | Investigation worker |
| PostgreSQL | Data, job queue, outbox and event history |
| Language analyzers (C#, Python) | Language-agnostic code evidence |

Four ecosystems share one database and one set of JSON Schema contracts. PostgreSQL is the only infrastructure you install, and Docker Compose runs it.

## Status

All 25 planned tasks are built; the hackathon summary, a ten-minute walkthrough and the honest list of what is not yet verified are in [docs/submission.md](docs/submission.md). In short: repository skeleton, Kiro steering and specs, a PostgreSQL Compose stack, an ASP.NET Core API (local accounts, project-scoped projects and incidents, demo seed), a Next.js web UI, and the job queue with a transactional outbox and live SignalR timeline. A Python LangGraph worker claims jobs and runs triage and log investigation, and every step appears live in the incident timeline. Structured logs are ingested through `POST /api/v1/projects/{id}/logs` ([docs/log-ingestion.md](docs/log-ingestion.md)); the log investigator turns them into evidence with source references, redacted excerpts and reliability notes. In the default replay mode the worker uses only recorded model runs; until runs are recorded (see `services/ai-worker/recordings/README.md`), triage reports that no recording exists and lists the facts it can derive. Every investigation ends with a report assembled from stored records, downloadable as Markdown ([docs/report.md](docs/report.md)). The demo project ships with about 1,600 simulated log records (DEMO DATA, see `demo/sample-ecommerce/README.md`); create an incident with a start time of 2026-01-15 10:05 UTC to investigate them. A second demo project, "Inventory service (DEMO DATA)", has a Python fixture repository and its own simulated logs. Project discovery reads a repository and reports languages, frameworks, build and test tools with the file behind each finding. The code investigator maps stack frames from the log evidence to C#, TypeScript and Python symbols and lists the commits before the incident that changed them ([docs/repositories.md](docs/repositories.md)). The test runner then runs the repository's own tests at that commit and at its parent in an isolated sandbox with no network access ([docs/sandbox.md](docs/sandbox.md)). The analyst and critic rank competing hypotheses by an investigative score (supporting minus contradicting evidence reliability, never a probability) and challenge each one ([docs/hypotheses.md](docs/hypotheses.md)). Incidents and evidence are searchable with PostgreSQL full-text search ([docs/search.md](docs/search.md)). Projects can connect GitHub, Jira and Slack; credentials are encrypted with AES-256-GCM and never shown again ([docs/integrations.md](docs/integrations.md)). Collectors send logs with project tokens (structured JSON or OpenTelemetry OTLP/HTTP), and monitoring systems create incidents through an HMAC-signed alert webhook ([docs/ingestion.md](docs/ingestion.md)). Jira issues and Slack messages are only sent after a project owner approves the exact text, and every step is kept in an append-only audit trail ([docs/approvals.md](docs/approvals.md)). New projects are set up with a five-step wizard (details, repository with read-only token guidance, discovery, optional log ingestion token, summary), and each incident page is split into tabs: summary, live investigation, evidence, root cause analysis, report and proposed actions. The selected tab is kept in the URL. Security hardening covers response headers and a content security policy, a cross-site request check for sessions, per-account sign-in locks, per-user limits on actions with side effects, a 1 MiB default body limit, sessions that end on password change, and dropped container capabilities; [docs/security.md](docs/security.md) also lists exactly what leaves the host. See `.kiro/specs/` for the plan.

Verified on the development machine: 93 API tests, 104 worker tests, 11 sandbox tests, and 13 browser tests on a fresh clone with a throwaway stack. Not yet verified: real GitHub, Jira and Slack accounts, recorded model runs, and CI on GitHub.

## Quick start

```bash
git clone https://github.com/<organization>/hauntops.git
cd hauntops
cp .env.example .env     # then replace every CHANGE_ME value (commands in docs/operations.md)
docker compose up -d --build --wait
```

On Windows, `powershell -ExecutionPolicy Bypass -File scripts/smoke-compose.ps1` creates `.env` with random values and starts the stack.

This starts PostgreSQL, the API (http://127.0.0.1:8080/health), the investigation worker, the test sandbox (internal network only) and the web UI at **http://127.0.0.1:3000**. With `HAUNTOPS_PROFILE=demo` (the default in `.env.example`) click **Explore the demo** on the login page. All seeded data is labelled DEMO DATA.

Backup, restore, upgrades and troubleshooting: [docs/operations.md](docs/operations.md).

### Tests

```bash
cd services/api && dotnet test          # needs Docker (Testcontainers)
cd services/ai-worker && uv run pytest  # needs Docker; applies database/schema.sql
cd apps/web && npm run lint && npm run e2e   # e2e needs the demo stack running
powershell -ExecutionPolicy Bypass -File scripts/e2e-fresh-install.ps1   # first-run setup e2e on a throwaway stack
powershell -ExecutionPolicy Bypass -File scripts/generate-contracts.ps1 -Check   # generated contract types are current
powershell -ExecutionPolicy Bypass -File scripts/export-schema.ps1 -Check       # database/schema.sql matches the migrations
```

## Accounts

- **First administrator:** set `HAUNTOPS_SETUP_TOKEN` in `.env` to a long random value, start the stack, then open http://127.0.0.1:3000/setup (the login page links to it while setup is open). Setup closes as soon as one administrator exists.
- **Users:** administrators create accounts in Settings and share the initial password privately. Everyone can change their own password in Settings.
- **Sharing:** project owners add and remove members on the project page. A project always keeps at least one owner.
- **Demo:** the demo profile also seeds a demo account (DEMO DATA) that signs in with "Explore the demo" and has no password.

## Data leaving your machine

With the default settings (replay mode, no integrations) nothing leaves the host. In live mode the worker sends the incident title, description, severity, reported times and project service names to the configured OpenAI-compatible endpoint, after redacting secret-like values. A connected GitHub repository is read through the GitHub API, and Jira or Slack receive only actions a project owner approved. The full list is in [docs/security.md](docs/security.md#what-leaves-the-host).

## Principles

1. Evidence before conclusions. Every finding links to a source.
2. Language agnostic core. Language support lives in adapters.
3. Honest uncertainty. Missing evidence and limits are reported.
4. Human-controlled actions. No automatic production changes.
5. Untrusted input. Logs, code and tool output are treated as potential prompt injection.
6. Demo and recorded data are always labelled.

## Repository layout

```text
.kiro/        steering, seven specs, development agents and hooks (part of the project)
apps/web/     Next.js UI (Task 3)
services/     ASP.NET Core API (Task 2) and Python worker (Task 5)
demo/         demo fixtures (DEMO DATA): logs and git history snapshots
contracts/    JSON Schema source of truth (see docs/contracts.md)
docs/         versions, contracts, troubleshooting, operations
scripts/      helper scripts
```

## License

MIT. See [LICENSE](LICENSE).
