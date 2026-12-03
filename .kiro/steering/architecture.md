# Architecture steering

Modular monorepo. No premature microservices.

```text
Next.js UI <-> ASP.NET Core API (REST + SignalR) <-> PostgreSQL <-> Python LangGraph worker
```

## Ownership
- API owns the schema and EF Core migrations, auth, project scoping, SignalR, and job/event creation.
- Python worker claims jobs with `FOR UPDATE SKIP LOCKED` and writes evidence, hypotheses, events and reports directly to PostgreSQL. It never runs migrations.
- Web calls the API only. No provider secrets or privileged logic in the browser.

## Contracts
JSON Schema under `contracts/` is the source of truth. C# and Pydantic types are generated from it. CI fails if generated code is stale.

## Messaging
PostgreSQL-backed job table plus transactional outbox. Events are persisted before SignalR broadcast. Clients recover by fetching event history. Keep a messaging abstraction so Redis Streams could be added later; do not implement both.

## Model providers
One provider interface with two implementations: `replay` (default, labelled "recorded run") and `live` (needs a key).

## Layers (API)
`HauntOps.Api`, `Application`, `Domain`, `Infrastructure`, `Contracts`. Add an abstraction only for a concrete use case.

## Versions
Target the newest stable runtime installed. Record versions in `docs/versions.md`.
