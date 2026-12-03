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

Work in progress. Tasks 1-3 are in place: repository skeleton, Kiro steering and specs, a PostgreSQL Compose stack, an ASP.NET Core API (local accounts, project-scoped projects and incidents, demo seed), and a Next.js web UI. The worker and investigation engine land in later tasks, so the Investigate button is disabled for now. See `.kiro/specs/` for the plan.

Verified: `scripts/smoke-compose.ps1` starts the Compose stack and PostgreSQL reports healthy.

## Quick start

```bash
git clone https://github.com/<organization>/hauntops.git
cd hauntops
cp .env.example .env     # then set POSTGRES_PASSWORD
docker compose up -d
```

Today this starts PostgreSQL, the API (http://127.0.0.1:8080/health) and the web UI at **http://127.0.0.1:3000**. With `HAUNTOPS_PROFILE=demo` (the default in `.env.example`) click **Explore the demo** on the login page. All seeded data is labelled DEMO DATA. Other services are added task by task.

### Tests

```bash
cd services/api && dotnet test          # needs Docker (Testcontainers)
cd apps/web && npm run lint && npm run e2e   # e2e needs the demo stack running
```

## Principles

1. Evidence before conclusions. Every finding links to a source.
2. Language agnostic core. Language support lives in adapters.
3. Honest uncertainty. Missing evidence and limits are reported.
4. Human-controlled actions. No automatic production changes.
5. Untrusted input. Logs, code and tool output are treated as potential prompt injection.
6. Demo and recorded data are always labelled.

## Repository layout

```text
.kiro/        steering, specs, hooks (part of the project)
apps/web/     Next.js UI (Task 3)
services/     ASP.NET Core API (Task 2) and Python worker (Task 5)
demo/         sample e-commerce fixtures (Tasks 6-7)
docs/         versions, troubleshooting, operations
scripts/      helper scripts
```

## License

MIT. See [LICENSE](LICENSE).
