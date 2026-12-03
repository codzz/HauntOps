# HauntOps
## Product, Architecture and Kiro Implementation Specification

**Category:** Frankenstein  
**Tagline:** When production breaks, AI hunts down the ghost.  
**Product type:** Open-source, self-hostable AI incident investigation platform  
**First interface:** Web application  
**Primary goal:** Help developers investigate software incidents across different languages and technology stacks without changing the HauntOps core.

---

# 1. Executive direction

Build HauntOps as a practical, extensible incident investigation platform. A developer should be able to start it, open a browser, connect a repository, submit an incident, and receive an evidence-linked investigation report.

HauntOps is not a monitoring platform, an autonomous production fixer, or a tool for one sample application. It is an investigation layer that connects to the tools a team already uses.

The first release must prioritize:
- A complete usable web UI.
- Simple self-hosted installation.
- A working end-to-end incident investigation.
- Repository and log evidence.
- Language-independent architecture.
- Honest, traceable conclusions.
- Human approval before external side effects.

Do not build a large distributed platform before proving this core experience.

## Product principles

1. **Evidence before conclusions.** Every important finding must point to a source.
2. **Language agnostic.** The core workflow must not depend on C#, Java, Python, Node.js, or another language.
3. **Simple to install.** The default self-hosted experience should require Docker, not manual installation of multiple databases.
4. **Useful without every integration.** A project with only a repository and a manually submitted incident should still be investigable.
5. **Honest uncertainty.** Clearly identify missing evidence, assumptions, and confidence limitations.
6. **Human-controlled actions.** Never change production automatically.
7. **Secure by default.** Treat logs, source files, issue descriptions, and tool outputs as untrusted input.
8. **Small, testable increments.** Build a working vertical slice before adding more agents or integrations.

---

# 2. Target users and use cases

Primary users:
- Software developers investigating application errors.
- Tech leads and engineering managers.
- SRE and DevOps engineers.
- Small engineering teams without a dedicated incident investigation platform.

Typical use cases:
- Investigate a sudden increase in HTTP 500 errors.
- Find a suspicious code change related to a production incident.
- Correlate logs with commits and deployments.
- Identify upstream/downstream service impact.
- Compare a current failure with previous incidents.
- Validate a proposed fix in a safe test environment.
- Generate a report that can be shared with the engineering team.

HauntOps should support monoliths, modular monoliths, microservices, and polyglot repositories. Do not assume that every project uses microservices or has complete observability.

---

# 3. User experience and product workflow

The web UI is part of the first release, not a later add-on.

## First-time user journey

1. User starts HauntOps using Docker Compose.
2. User opens the web application in a browser.
3. User creates a local account or signs in.
4. User creates a project.
5. User connects a GitHub repository, or uses a demo project.
6. HauntOps scans the repository and shows detected languages, frameworks, build tools, and test frameworks.
7. User optionally configures a log/observability provider.
8. User submits an incident manually or sends an alert webhook.
9. User watches the investigation timeline.
10. User reviews the evidence, hypotheses, and report.
11. User approves or rejects any proposed external action.

A user must be able to try the demo without configuring GitHub, Jira, Slack, Qdrant, or a cloud AI account. Provide a clearly labelled demo mode with sample data. Never present demo data as live customer evidence.

## Primary navigation

Keep the initial navigation small:

1. Overview
2. Projects
3. Incidents
4. Integrations
5. Settings

Within a project, provide:
- Project overview
- Services and technology discovery
- Incidents
- Evidence
- Investigation history
- Project integrations

Within an incident, provide:
- Summary
- Live investigation
- Evidence
- Root cause analysis
- Report
- Proposed actions

Do not create separate navigation items for every internal agent or technical subsystem.

## Required first-release screens

### A. Dashboard

Show:
- Open and investigating incidents
- Critical/high-severity incidents
- Recently resolved incidents
- Recent project activity
- Recent investigations
- Actual agent activity
- Clear empty states for a new installation

Avoid vanity metrics if there is not enough real data to calculate them.

### B. Projects

Show:
- Project name and description
- Repository connection status
- Detected languages and frameworks
- Default branch
- Last discovery time
- Available integrations
- Recent incidents

### C. Project onboarding

Use a guided, short flow:
1. Project details.
2. Repository connection or demo project.
3. Automatic discovery.
4. Optional observability integration.
5. Completion summary.

Explain permissions before requesting credentials. Prefer read-only repository permissions.

### D. Incidents

Provide:
- Search and filters
- Severity and status
- Project and service
- Source and timestamps
- Create incident action
- Clear status labels

### E. Incident detail and live investigation

Show a readable timeline of real persisted events:
- Incident received
- Triage completed
- Evidence sources queried
- Agent started/completed/failed
- Hypothesis created or updated
- Test proposed or executed
- Report generated
- Approval requested or action completed

Do not fabricate activity or animate progress that is not backed by actual events. Show when an agent is waiting, unavailable, or failed.

### F. Root cause analysis

Show:
- Ranked hypotheses
- Short explanation
- Supporting evidence
- Contradicting evidence
- Related files, commits, logs, traces, and deployments
- Investigation score and how it is interpreted
- What remains unknown
- Suggested verification steps

Do not label an uncalibrated LLM score as a statistical probability.

### G. Integrations

Show providers by category:
- Source control
- Logs and observability
- CI/CD
- Issue tracking
- Notifications
- AI model providers

Clearly distinguish Connected, Available, Optional, and Not configured.

### H. Approval center

For every proposed external action show:
- Action and destination
- Why it is proposed
- Evidence supporting it
- Risk and expected impact
- Test results
- Approve and reject controls
- Audit history

---

# 4. Installation and deployment philosophy

## Default: one-command self-hosted installation

The default user must not need to install PostgreSQL, Redis, Qdrant, or a graph database manually.

Provide a Docker Compose deployment that starts:
- HauntOps web UI
- HauntOps ASP.NET Core API
- HauntOps Python AI worker
- PostgreSQL

The initial version should use PostgreSQL for application storage and background job coordination. Do not require Redis or Qdrant for the basic installation.

The quick-start experience should be:

```bash
git clone https://github.com/<organization>/hauntops.git
cd hauntops
cp .env.example .env
```

Then the user edits the required secrets/model configuration and runs:

```bash
docker compose up -d
```

Open the documented local URL in a browser.

The repository must include:
- `.env.example` with safe placeholders
- Dockerfiles for each application component
- Docker Compose health checks
- Persistent PostgreSQL volume
- Database migration startup process
- Clear logs and troubleshooting instructions
- A demo mode that works without external integrations

Never commit real credentials. Generate or require a unique secret for non-demo installations. Document how to back up and restore PostgreSQL.

## Installation profiles

Support three deployment profiles over time:

**1. Demo / quick start**
- Docker Compose
- PostgreSQL
- Built-in sample project and sample incident
- User can explore the UI without external integrations
- Clearly mark all sample data as demo data

**2. Standard self-hosted**
- Docker Compose
- PostgreSQL
- Web, API, and AI worker
- User connects their own repositories, AI provider, and optional telemetry

**3. Advanced**
- Optional Redis Streams for higher-throughput job/event processing
- Optional Qdrant for semantic retrieval at larger scale
- External PostgreSQL
- Separate sandbox execution service
- External secrets manager and production deployment configuration

Do not make the advanced profile a prerequisite for the standard experience.

---

# 5. Architecture

Use a modular monorepo with clear boundaries. Avoid premature microservices.

## Technology choices

| Area | Choice | Required in first release |
|---|---|---|
| Web UI | Next.js, React, TypeScript | Yes |
| UI components | Tailwind CSS, shadcn/ui | Yes |
| Backend API | ASP.NET Core, .NET 10 | Yes |
| AI orchestration | Python, LangGraph | Yes |
| AI output validation | Pydantic | Yes |
| Main database | PostgreSQL | Yes |
| Background jobs | PostgreSQL-backed job/outbox pattern | Yes |
| Live updates | SignalR | Yes |
| Code parsing | Tree-sitter / native language adapters | Incremental |
| Semantic search | PostgreSQL full-text search initially | Yes, basic |
| Vector search | pgvector or Qdrant adapter | Optional |
| High-throughput messaging | Redis Streams | Optional later |
| Relationship graph | PostgreSQL relationships + NetworkX in worker | Incremental |
| Test execution | Restricted sandbox runner | Add after core workflow |

Use supported, stable versions at implementation time. Do not blindly pin outdated versions. Record chosen versions in the repository and lock files.

## Component responsibilities

### Next.js web application
Owns:
- Dashboard and project experience
- Incident creation and review
- Investigation timeline
- Evidence and hypothesis visualization
- Integration configuration UI
- Approval experience

It must call the backend API. Do not put provider secrets or privileged integration logic in the browser.

### ASP.NET Core API
Owns:
- Authentication and authorization
- Users, projects, and project configuration
- Incident and investigation lifecycle
- Integration metadata and credential references
- Evidence and hypothesis persistence
- Approval and audit records
- Report access
- SignalR hub
- Job creation and event persistence

Use a pragmatic layered solution:
- `HauntOps.Api`
- `HauntOps.Application`
- `HauntOps.Domain`
- `HauntOps.Infrastructure`
- `HauntOps.Contracts`

Do not add abstractions without a concrete use case. Use EF Core and migrations initially.

### Python AI worker
Owns:
- LangGraph investigation workflow
- Agent execution
- Language analyzer orchestration
- Evidence correlation and retrieval
- Structured model outputs
- Safe test-runner orchestration
- Publishing investigation events

The worker is a background process. Do not add FastAPI unless a later feature genuinely requires a separate HTTP service.

### PostgreSQL
PostgreSQL is the source of truth for:
- Users and projects
- Integrations metadata
- Incidents and investigations
- Jobs and outbox records
- Agent runs
- Evidence and hypotheses
- Test runs
- Approvals
- Events and reports
- Audit history

Use JSONB for flexible provider metadata and structured agent payloads, not as a substitute for relational design.

### Background processing without Redis initially

Use a PostgreSQL-backed job queue and transactional outbox pattern for the first release.

Requirements:
- A job is committed in the same transaction as the state that requires it.
- Workers claim jobs safely using row locking, such as `FOR UPDATE SKIP LOCKED`.
- Jobs have status, attempts, availability time, lease/lock expiry, and error details.
- Processing is idempotent.
- Retries are bounded with backoff.
- Permanently failed jobs are visible and can be inspected/retried by an authorized operator.
- Events are persisted before being sent to SignalR.

Create a messaging abstraction so Redis Streams can be introduced later without rewriting the domain workflow. Do not implement both PostgreSQL jobs and Redis Streams in the first release.

### SignalR

Use SignalR for browser updates. PostgreSQL remains the durable event history. If the browser disconnects, it must be able to reload events from the API.

### Optional retrieval services

- Start with PostgreSQL full-text search for incident history.
- Consider pgvector when embedding retrieval becomes useful.
- Support Qdrant through an optional vector-store adapter if scale or operational needs justify it.
- Do not require a separate graph database. Store canonical relationships in PostgreSQL. Use NetworkX as a Python library when graph analysis is needed.

---

# 6. Language-agnostic integration design

The platform must not hardcode language-specific behavior into the core workflow.

Define stable adapter contracts. The core calls interfaces; adapters implement provider- or language-specific behavior.

## 6.1 Repository/source-control adapter

Design a common interface for:
- GitHub
- GitLab
- Azure DevOps

Capabilities:
- Repository metadata and branches
- Directory trees and file contents
- Commit history and diffs
- Pull/merge request metadata
- Changed files in an incident time window

Use least-privilege read-only access by default. Store credentials securely and never expose them to model prompts.

## 6.2 Project discovery and language adapters

Discovery should identify:
- Languages
- Frameworks
- Build systems
- Project/solution/module boundaries
- Test frameworks
- Dependency manifests
- Common service entry points where detectable

Initial language support should be incremental:
1. Python and C# for the first meaningful implementation.
2. TypeScript/JavaScript next.
3. Java and Go after the adapter contract is stable.

Use Tree-sitter where useful, and native tooling where it improves accuracy:
- Roslyn / .NET tooling for C#
- Python AST and ecosystem tooling
- TypeScript compiler/ESLint tooling
- Java ecosystem tooling
- Go tooling

Do not build a full compiler. Return useful findings with source references and explicit limitations.

Common analyzer output should include:
- Analyzer name and version
- Language and framework
- Finding type
- Summary
- File path
- Start/end line where available
- Symbol or method where available
- Related commit
- Evidence references
- Limitations

## 6.3 Observability adapter

Define a common interface for:
- Structured logs
- Metrics
- Distributed traces
- Alert ingestion

Start with:
- Generic webhook alert ingestion
- A documented structured-log ingestion contract
- OpenTelemetry-compatible integration path

Design optional adapters for Prometheus, Grafana Loki, Elastic, and Azure Monitor/Application Insights. Do not advertise an integration as supported until it is implemented and tested.

## 6.4 CI/CD adapter

Design interfaces for:
- GitHub Actions
- GitLab CI
- Azure Pipelines
- Jenkins

Retrieve build, deployment, and test information when access is available. Keep CI/CD optional.

## 6.5 Test-runner adapter

Define a common contract for discovering and running project tests.

Initial commands may include:
- `dotnet test`
- `pytest`
- `npm test`
- Maven/Gradle test tasks
- `go test`

Never execute an arbitrary command suggested by an LLM. Test execution must use a policy-approved runner in an isolated environment with resource limits, timeout, restricted network, and no production credentials.

The first demo may use a prebuilt isolated test fixture. Do not expose the API or AI worker to unrestricted host Docker access.

---

# 7. Incident investigation engine

Use LangGraph for orchestration and Pydantic for structured agent input/output validation.

Start with a small number of agents that produce real value. Do not create nine superficial agents just to increase the count.

## Initial agents

### 1. Triage agent
- Understand incident description and alert fields.
- Classify severity.
- Identify likely affected project/services.
- Establish a time window.
- List missing information.

### 2. Log investigator
- Search available logs.
- Identify recurring errors and anomalies.
- Correlate timestamps and request identifiers.
- Return references to original records.
- State when logs are unavailable.

### 3. Code investigator
- Inspect repository files and recent commits.
- Use language adapters.
- Identify suspicious changes relevant to the incident.
- Return file paths, line references, commit IDs, and reasoning.
- Distinguish correlation from proof of causation.

### 4. Root-cause analyst and critic
Initially this can be one graph stage with separate structured roles. It must:
- Generate competing hypotheses.
- Link supporting and contradicting evidence.
- Identify missing evidence.
- Challenge unsupported claims.
- Request a bounded targeted investigation if required.
- Rank hypotheses using a clearly described heuristic score.

### Later agents
Add dependency analysis, historical knowledge retrieval, QA validation, and report/action preparation when the first workflow is reliable.

## Workflow

1. Validate incoming incident.
2. Create incident and investigation records.
3. Triage.
4. Identify relevant project, service, and time window.
5. Retrieve logs and repository context available to the project.
6. Run code analysis.
7. Aggregate and persist evidence.
8. Generate competing hypotheses.
9. Critique the hypotheses.
10. If needed, perform one or more bounded targeted evidence retrieval steps.
11. Generate the incident report.
12. Prepare optional actions for human approval.
13. Complete the investigation.

Add QA validation as a subsequent phase after a secure test sandbox exists.

## Agent output rules

All agent outputs must be structured and validated. Include:
- Status
- Summary
- Findings
- Evidence IDs
- Missing information
- Limitations
- Errors, if any

A hypothesis should include:
- Hypothesis ID
- Explanation
- Investigative score and scoring rationale
- Supporting evidence IDs
- Contradicting evidence IDs
- Affected services
- Verification plan
- Status

No agent may invent a commit, log entry, test result, source line, or integration response. If an external source cannot be queried, record that limitation.

Set bounded retries, timeouts, token budgets, and maximum graph iterations.

---

# 8. Evidence, history, and relationships

Every important finding must be represented as evidence.

Evidence fields:
- ID
- Tenant/project/incident/investigation IDs
- Evidence type
- Provider/source
- Source reference or URL where available
- Title and summary
- Timestamp of original event
- Collection timestamp
- Content or safely stored excerpt
- Metadata
- Reliability/quality notes

Use a relational `hypothesis_evidence` table to link hypotheses to supporting or contradicting evidence.

Enforce project/tenant scoping in every query and retrieval operation. Never allow one project's evidence to appear in another project's investigation.

Historical retrieval:
- First release: PostgreSQL full-text search.
- Later: optional embeddings through pgvector or Qdrant.
- Retrieval results must retain source references and project scope.

Service relationships:
- Store canonical service and dependency relationships in PostgreSQL.
- Use NetworkX in the worker for graph analysis when useful.
- Do not require a separate graph database for the first release.

---

# 9. Database model

Create migrations for the minimum practical schema:

- `users`
- `projects`
- `project_services`
- `service_dependencies`
- `integrations`
- `project_discovery_records`
- `incidents`
- `investigations`
- `investigation_jobs`
- `agent_runs`
- `evidence`
- `hypotheses`
- `hypothesis_evidence`
- `test_runs`
- `approvals`
- `incident_events`
- `incident_reports`
- `outbox_messages`

Requirements:
- Proper primary and foreign keys.
- Project/tenant ownership and authorization checks.
- Indexes for status, severity, project, timestamps, and event retrieval.
- Idempotency keys for webhook and job processing.
- Audit history for approvals and external actions.
- Safe credential storage or references to a secrets manager.
- No plaintext provider tokens in logs, events, or model prompts.

Keep the initial schema small. Add tables when a real feature requires them.

---

# 10. API and real-time contracts

Use versioned REST APIs.

## Projects
- `POST /api/v1/projects`
- `GET /api/v1/projects`
- `GET /api/v1/projects/{id}`
- `POST /api/v1/projects/{id}/discover`

## Incidents
- `POST /api/v1/incidents`
- `GET /api/v1/incidents`
- `GET /api/v1/incidents/{id}`
- `POST /api/v1/incidents/{id}/investigate`

## Investigations
- `GET /api/v1/investigations/{id}`
- `GET /api/v1/investigations/{id}/events`

## Evidence and reports
- `GET /api/v1/incidents/{id}/evidence`
- `GET /api/v1/incidents/{id}/hypotheses`
- `GET /api/v1/incidents/{id}/report`

## Approvals
- `GET /api/v1/approvals`
- `POST /api/v1/approvals/{id}/approve`
- `POST /api/v1/approvals/{id}/reject`

## Integrations and webhooks
- `GET /api/v1/integrations`
- `POST /api/v1/integrations`
- `DELETE /api/v1/integrations/{id}`
- `POST /api/v1/webhooks/alerts`

Use SignalR for real-time events. Define event names and payloads in shared, versioned contracts. Persist events before broadcasting. The client must be able to recover by fetching event history after reconnecting.

---

# 11. Integrations and AI providers

## Integrations

Make integrations optional and independently configurable:
- GitHub/GitLab/Azure DevOps
- Generic webhook/OpenTelemetry
- Jira
- Slack
- CI/CD providers

The application must still start and support manual incidents without these integrations.

Provide clear connection status, permission explanation, test-connection action, and disconnect/revoke behavior.

## AI model providers

Create a model-provider abstraction so the investigation engine is not tied to one LLM vendor.

Allow configuration of:
- Provider
- Model
- API endpoint where applicable
- API key/credential reference
- Temperature and token limits where supported

Support compatible hosted providers first. Design for local/self-hosted compatible models later.

Never hardcode API keys. Do not require a particular paid AI provider just to explore demo mode.

---

# 12. Approval and remediation policy

HauntOps is an investigation and recommendation platform in its first release, not an autonomous production remediation system.

Potential future approval-controlled actions:
- Create a Jira issue or add a comment.
- Send a Slack notification.
- Create a pull request.
- Trigger an approved non-production workflow.
- Run an approved test.

Every action must show its destination, reason, evidence, risk, expected impact, and test results.

No production code changes, production deployments, destructive operations, or unrestricted shell execution in the MVP.

Record approval/rejection actor, timestamp, payload, and external execution result.

---

# 13. Security and privacy

Implement:
- Secure session/authentication design.
- Project-level authorization.
- Tenant isolation if multi-tenant mode is implemented.
- Least-privilege provider permissions.
- Encryption for stored credentials.
- Secret redaction.
- Webhook signature validation where supported.
- Rate limiting and input validation.
- Audit logging.
- Restricted test execution.
- No unrestricted agent shell or network access.

Treat repository files, logs, issue descriptions, commit messages, and tool responses as untrusted content and potential prompt injection.

Separate trusted system instructions from retrieved content. Retrieved content must never be allowed to override tool permissions or security policy.

Do not send unnecessary sensitive production data to an AI provider. Document what data leaves the self-hosted environment when a hosted model is configured.

---

# 14. Repository structure

Use this as a guide, not a reason to create empty projects:

```text
hauntops/
├── .kiro/
│   ├── steering/
│   ├── specs/
│   ├── agents/
│   └── hooks/
├── apps/
│   └── web/
├── services/
│   ├── api/
│   │   ├── HauntOps.Api/
│   │   ├── HauntOps.Application/
│   │   ├── HauntOps.Domain/
│   │   ├── HauntOps.Infrastructure/
│   │   └── HauntOps.Contracts/
│   └── ai-worker/
│       ├── agents/
│       ├── workflows/
│       ├── tools/
│       ├── analyzers/
│       ├── integrations/
│       ├── knowledge/
│       ├── workers/
│       └── schemas/
├── adapters/
│   ├── languages/
│   │   ├── csharp/
│   │   ├── python/
│   │   ├── typescript/
│   │   ├── java/
│   │   └── go/
│   ├── source-control/
│   ├── observability/
│   ├── cicd/
│   └── test-runners/
├── database/
│   └── migrations/
├── deploy/
│   └── docker/
├── demo/
│   └── sample-ecommerce/
├── docs/
├── tests/
├── docker-compose.yml
├── .env.example
├── .gitignore
├── LICENSE
└── README.md
```

---

# 15. Kiro IDE instructions

Use Kiro as the engineering workspace and keep its project context in the repository.

Before major implementation:

1. Inspect the current workspace and existing files.
2. Create steering documents:
   - `.kiro/steering/product.md`
   - `.kiro/steering/architecture.md`
   - `.kiro/steering/coding-standards.md`
   - `.kiro/steering/security.md`
3. Create focused specs:
   - Core platform and UI
   - Project onboarding and discovery
   - Incident investigation engine
   - Evidence and reporting
   - Integration adapters
   - Approval and audit
   - Self-hosted deployment
4. Define API contracts and database migrations.
5. Define PostgreSQL job/outbox contracts.
6. Produce an incremental implementation plan with acceptance criteria.
7. Identify risks and unresolved decisions.

Create development-time Kiro agents for:
- Backend engineering
- Frontend engineering
- AI engineering
- QA/testing
- Security review

These are development assistants. They are not the runtime HauntOps incident agents.

Use only currently supported Kiro hook configuration. Verify hook event names and schemas from the installed Kiro environment/documentation. Do not invent configuration.

Do not ask Kiro to generate the entire product in one pass. Implement and verify one vertical slice at a time.

---

# 16. Implementation roadmap

## Milestone 0 — Workspace and product foundation

- Inspect repository.
- Create Kiro steering and specs.
- Agree on API, database, and job contracts.
- Create `.env.example`, Docker Compose, and README skeleton.
- Confirm the one-command installation path.

**Acceptance:** a contributor understands the architecture and can start the required infrastructure with the documented command.

## Milestone 1 — Working platform and UI

- Next.js application shell and navigation.
- ASP.NET Core API.
- PostgreSQL migrations.
- Authentication appropriate for the initial deployment.
- Projects and incidents CRUD.
- Docker Compose with health checks and persistent volume.
- Demo project and sample incident.
- Dashboard, projects, incidents, and incident detail screens.

**Acceptance:** a user can start HauntOps, open the UI, create a project, and create an incident. Demo data is clearly identified.

## Milestone 2 — First real investigation

- Python worker.
- PostgreSQL job queue and outbox.
- Shared validated contracts.
- LangGraph workflow.
- Triage agent.
- Log investigator using a documented sample log source.
- Code investigator using a connected repository or demo fixture.
- Root-cause analyst/critic.
- Evidence and event persistence.
- SignalR live timeline.
- Report generation.

**Acceptance:** one incident can travel from creation through real evidence collection to a persisted, evidence-linked report. The UI shows actual events.

## Milestone 3 — Reusable language adapters

- Project discovery.
- C# and Python analyzers.
- Common analyzer contract.
- TypeScript/JavaScript adapter.
- Java and Go adapters as follow-up work.
- Test framework discovery.
- Clear unsupported-language behavior.

**Acceptance:** at least two different languages can be investigated end to end without changing the core workflow.

## Milestone 4 — Integrations and knowledge

- GitHub integration.
- Generic alert webhook.
- OpenTelemetry integration path.
- PostgreSQL full-text historical search.
- Optional pgvector/Qdrant provider.
- Jira action requiring approval.
- Slack notification requiring approval.

**Acceptance:** connected integrations return real data and failures/permission gaps are visible to users.

## Milestone 5 — Safe validation and hardening

- Restricted test execution service.
- Resource and timeout limits.
- Audit trail and approval controls.
- Security and tenant/project isolation tests.
- Backup/restore instructions.
- Operational health checks.

**Acceptance:** tests run only in the restricted environment and no unapproved external action executes.

---

# 17. Demonstration scenario

Provide a self-contained sample e-commerce project containing:
- Order Service
- Payment Service
- Customer Service

Include a reproducible HTTP 500 incident caused by a recent code change that introduces a null customer reference.

The demonstration should show:
1. Incident received.
2. Relevant logs retrieved.
3. Repository and recent commit inspected.
4. Suspicious mapping change identified.
5. Evidence correlated.
6. Hypothesis challenged.
7. Test or reproduction performed in a safe fixture.
8. Evidence-linked report generated.
9. Jira action prepared for approval, if Jira is configured.

This is a demo fixture only. Do not hardcode its service names, error messages, commit, or root cause into the core engine.

Provide a no-integration demo mode so judges and first-time users can experience the product without configuring external accounts. Clearly label simulated fixture data.

---

# 18. Quality and definition of done

The MVP is not complete just because the dashboard looks polished.

It must demonstrate:
- One-command self-hosted startup.
- Browser-based UI.
- Project creation and repository onboarding.
- Language discovery.
- Incident creation.
- Real evidence retrieval from at least one source.
- Multiple meaningful investigation stages.
- Structured hypotheses with evidence links.
- Explicit uncertainty and missing-evidence reporting.
- Persisted timeline and report.
- Project-scoped data access.
- Human approval before external side effects.
- At least two language paths demonstrated end to end.
- Automated tests for critical workflows.

Never present fake agent output, fabricated evidence, or simulated provider success as real functionality.

---

# 19. Non-goals for the first release

Do not build these before the core workflow works:

- Mandatory Redis deployment.
- Mandatory Qdrant deployment.
- Separate graph database.
- Kubernetes deployment.
- Complex enterprise multi-tenancy.
- Nine independent agents with shallow capabilities.
- Automatic production remediation.
- Every possible language and provider.
- A mandatory SDK embedded in customer applications.
- A complex plugin marketplace.
- A large microservices architecture.

Design extension points where justified, but implement only what the first working product needs.

---

# 20. First instruction to Kiro

Start by inspecting the repository. Do not immediately generate the entire application.

Return:
1. A concise architecture summary.
2. Proposed repository tree.
3. Initial database schema.
4. API contracts.
5. PostgreSQL job/outbox design.
6. Docker Compose service plan.
7. Kiro steering and spec files to create.
8. A milestone plan with acceptance criteria.
9. Security risks and unresolved decisions.

Then create the steering/specification files. Wait for review before large implementation changes.

After that, implement Milestone 1 and keep the application runnable. Proceed milestone by milestone, testing each end-to-end path before adding more capabilities.

**Final engineering objective:** A developer should be able to run HauntOps with one documented command, open a browser, connect a repository, submit an incident, and see a real, evidence-linked investigation—without manually installing or configuring several infrastructure products.
