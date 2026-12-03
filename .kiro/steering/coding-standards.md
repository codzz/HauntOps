# Coding standards

## General
- Follow existing conventions. Keep changes scoped to the current task.
- No unrequested features or abstractions (YAGNI).
- Every query that touches project data filters by project and checks the caller's access.
- Write tests for critical workflows: auth and isolation, job claiming, event ordering, schema validation, evidence citation.

## C# (API)
- Nullable reference types on. File-scoped namespaces.
- EF Core migrations only; no manual schema changes.
- Validate input at the API boundary. Return problem details for errors.
- Async all the way; pass `CancellationToken`.

## Python (worker)
- Type hints everywhere. Pydantic models for all agent input and output.
- Bounded retries, timeouts, token budgets and graph iteration limits.
- No agent may invent a commit, log line, test result, source line or integration response. If a source is unavailable, record the limitation.

## TypeScript (web)
- Strict mode. Server state fetched from the API; no secrets in client code.
- Show real persisted events only. No fake progress animation.
- Always show empty, loading, error and "demo data" states.

## Commits
Small, one task per commit. Never commit `.env` or credentials.
