# Core platform and UI: design

- API: ASP.NET Core (`net10.0`), layered as Api, Application, Domain, Infrastructure, Contracts. EF Core + Npgsql, migrations applied on startup.
- Schema (slice): users, projects, project_services, incidents, investigations, investigation_jobs, agent_runs, evidence, hypotheses, hypothesis_evidence, incident_events, incident_reports, approvals, outbox_messages. Indexes on status, severity, project and timestamps. Idempotency keys on jobs and webhooks.
- Auth: ASP.NET Core Identity password hasher, cookie sessions.
- Messaging: `investigation_jobs` with status, attempts, available_at, lease_expires_at, last_error. Outbox rows are written in the same transaction as state changes. A hosted service publishes persisted events to a SignalR hub.
- Web: Next.js, Tailwind, shadcn/ui. Calls the API only. Nav: Overview, Projects, Incidents, Integrations, Settings.
- Contracts: JSON Schema in `contracts/`, generated C# and Pydantic types.

## Tests
Integration tests with Testcontainers (requires Docker) for migrations, constraints, authorization and cross-project isolation, transactional enqueue and event replay.
