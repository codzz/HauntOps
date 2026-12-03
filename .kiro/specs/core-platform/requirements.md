# Core platform and UI: requirements

## Introduction
Browser-based HauntOps with local accounts, projects and incidents, backed by PostgreSQL. Covers Tasks 2-4 of the implementation plan.

## Requirements

### R1 Sign in
**User story:** As a developer, I want to sign in with a local account so my projects are private.
- WHEN valid credentials are submitted THEN the system SHALL start a cookie session.
- WHEN the profile is `demo` THEN the system SHALL seed a demo user, project and incident, each labelled DEMO DATA.
- Passwords SHALL be stored hashed.

### R2 Projects
- A user SHALL create, list and view projects they have access to.
- Every project query SHALL be scoped to the caller's access. A user SHALL NOT see another project's data.

### R3 Incidents
- A user SHALL create incidents with title, description, severity, project and optional service.
- The incident list SHALL support search and filters by status, severity and project.

### R4 Live timeline
- WHEN an investigation is requested THEN the API SHALL persist the job and the first event in one transaction.
- Events SHALL be persisted before being broadcast over SignalR.
- WHEN a client reconnects THEN it SHALL recover events via `GET /api/v1/investigations/{id}/events`.
- The UI SHALL show only persisted events.

### R5 Health
- The API SHALL expose `/health` and apply migrations on startup.
