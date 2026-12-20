<p align="center">
  <img src="docs/assets/hauntops-logo.png" alt="HauntOps" width="520">
</p>

<p align="center">
  <b>When production breaks, HauntOps hunts down the ghost, and shows you every footprint it followed.</b>
</p>

<p align="center">
  <a href="https://hauntops.codzz.com/">Website</a> ·
  <a href="#try-it-in-five-minutes">Try it</a> ·
  <a href="#features">Features</a> ·
  <a href="#what-you-will-see">Screenshots</a> ·
  <a href="#how-it-works">How it works</a> ·
  <a href="#point-it-at-your-own-system">Use your own system</a> ·
  <a href="docs/submission.md">Kiroween write-up</a> ·
  <a href="https://dev.to/codzz/hauntops-an-incident-investigator-that-has-to-show-its-evidence-136j">Introduction article</a>
</p>

<p align="center">
  <a href="https://github.com/codzz/HauntOps/actions/workflows/ci.yml"><img alt="CI" src="https://github.com/codzz/HauntOps/actions/workflows/ci.yml/badge.svg?branch=main"></a>
  <a href="https://github.com/codzz/HauntOps/releases/latest"><img alt="Latest release" src="https://img.shields.io/github/v/release/codzz/HauntOps"></a>
  <img alt="License: MIT" src="https://img.shields.io/badge/license-MIT-green">
  <img alt="Self-hosted" src="https://img.shields.io/badge/self--hosted-Docker%20Compose-blue">
  <img alt="No API key needed" src="https://img.shields.io/badge/demo-no%20API%20key%20needed-brightgreen">
  <img alt="Built with Kiro" src="https://img.shields.io/badge/built%20with-Kiro-7b3fe4">
</p>

---

HauntOps is an open-source, self-hosted incident investigator. An alert from your monitoring tool opens an incident automatically, or you open one by hand. One click starts the investigation. HauntOps then reads your logs, maps stack traces to source code, finds the commits that touched that code, runs your own tests before and after the suspect commit, and ranks the competing explanations.

Every claim in the result links to a stored piece of evidence. When evidence is missing, the report says so. HauntOps never touches production, and it sends nothing to Jira or Slack until a person approves the exact text.

If HauntOps is useful to you, a star helps other people find it. Questions and ideas are welcome in [Discussions](https://github.com/codzz/HauntOps/discussions), and [CONTRIBUTING.md](CONTRIBUTING.md) explains how to help.

<p align="center">
  <img src="docs/assets/screenshots/root-cause.png" alt="Root cause analysis: ranked hypotheses, each with its investigative score worked out from the evidence behind it" width="900">
  <br><sub>Ranked hypotheses. The score is arithmetic over evidence you can open, not a confidence percentage.</sub>
</p>

## Features

### Investigation
- **One-click investigation.** It reads your logs and metrics, maps stack frames to source code and to the commits that changed them, runs your tests before and after the suspect commit, and writes a report. You can also let it start by itself (see Incidents below).
- **A live timeline.** Each stage appears in the UI as soon as it is stored. The timeline recovers from stored history if the connection drops, and you can cancel a running investigation.
- **Competing hypotheses, each one challenged.** A critic stage tests every explanation. The investigative score is arithmetic over evidence you can open, never presented as a probability.
- **Your own tests in a sandbox.** .NET, pytest, Jest, Vitest, Mocha, Go, Maven or Gradle tests run at the suspect commit and at its parent, in a locked-down container with no internet and no credentials. Dependencies come from offline caches built into the image.
- **Evidence for every claim.** The report cites stored evidence (E1, E2, …) and lists what is still unknown. You can download it as Markdown or open a printable postmortem to print or save as PDF.
- **Verdicts on hypotheses.** People mark which hypothesis was the real cause. The Overview tracks the investigator's accuracy: how often the cause was ranked first or in the top three.
- **Works with no model.** Only triage uses a model, and the other stages are deterministic. The offline demo replays recorded runs.

### Incidents
- **Many ways in.** Open incidents by hand, from HMAC-signed webhooks, or from Alertmanager and Grafana receivers. Optional detection opens them from bursts of errors in stored logs. Repeated alert deliveries are de-duplicated, and a resolved alert resolves its incident.
- **Auto-investigate.** Optional per project, off by default: every new incident starts an investigation within about 15 seconds.
- **Teamwork.** Incidents have assignees, comments, severity and status. Every incident keeps a history of who reported, edited, assigned, resolved or reopened it, and when, along with every investigation it had.
- **Find things fast.** Filter incidents by project, service, status, severity, source, assignee and creation date. Full-text search covers incidents and evidence.
- **Overview dashboard.** Widgets you can show or hide: needs attention, incident activity, unresolved by severity and by project, recent and recently resolved incidents, agent activity, and investigator accuracy.

### Actions and integrations
- **A person approves every outside action.** Jira issues and Slack messages show the exact text before approval. Failures are recorded honestly, and an owner can try again with the same content.
- **Pick your model provider.** Choose it in Settings: OpenAI, Anthropic, Azure OpenAI, Amazon Bedrock, Google Vertex AI, Google Gemini, OpenRouter, Ollama, or any OpenAI-compatible server. Saving tests it, and the next investigation uses it without a restart. Add fallback models, let projects pick their own, and see tokens and cost per model and project ([docs/models.md](docs/models.md)).
- **GitHub, GitHub Enterprise, GitLab and Azure DevOps.** Public repositories need no token; private ones need a read-only token. Self-hosted GitLab and GitHub Enterprise servers work too. A discovery step finds the languages, frameworks and test tools, and shows the file behind each finding.
- **Log ingestion.** Send structured JSON or OpenTelemetry OTLP/HTTP, gzip, deflate or Brotli compressed. Secrets are redacted before storage, and old logs are deleted after a retention period you set.
- **Deployment records.** Runs from GitHub Actions, GitLab CI, Azure Pipelines or Jenkins show what was released before the incident, and the analyst weighs them.
- **Logs and metrics where they already are.** Investigations read Grafana Loki, Elastic and Azure Monitor for the incident's window, and run your Prometheus queries to see which metrics rose when it started.

### Security and operations
- **Scripts and exports.** Personal API keys (read-only or read-and-write), CSV and JSON exports of incidents and audit trails, and report text you can edit with every version kept ([docs/api.md](docs/api.md)).
- **Logs stay data.** Log text is treated as untrusted. Prompt injection inside a log stays evidence and never becomes an instruction to the model.
- **Project isolation and roles.** Every read and write is checked against project membership. Projects have owners and members, and administrators manage the installation.
- **Account protection.** Accounts lock after repeated failed sign-ins. Users can sign out everywhere, and administrators can disable accounts or force a password change.
- **Single sign-on, two-step sign-in and invitations.** OpenID Connect with any standard provider, authenticator-app codes with recovery codes, password reset and email change by email (or by a link an administrator passes on), and invitations. Administrators can look after every project. See [docs/accounts.md](docs/accounts.md).
- **Encrypted credentials.** Credentials are encrypted with AES-256-GCM and only their last four characters are ever shown. The encryption key can be rotated.
- **Hardening and audit.** A content security policy, cross-site request checks, rate limits and containers with dropped capabilities. An append-only audit trail and a system status page are available to administrators.
- **Notifications, metrics, HTTPS and backups.** A notification bell (with browser notifications) for finished investigations, waiting approvals and failed jobs, plus optional email and Slack. Prometheus metrics, an HTTPS profile with automatic certificates, and backup and restore scripts that CI tests on every change. See [docs/operations.md](docs/operations.md).
- **Self-hosted and simple.** Docker Compose with PostgreSQL as the only infrastructure: no Redis, no vector database, no message broker.

## Try it in five minutes

You need Docker with Compose v2: about 6 GB of disk and 4 GB of memory for Docker. You don't need an account, an API key or a model. The demo is fully offline.

```bash
git clone https://github.com/codzz/HauntOps.git
cd HauntOps
./scripts/quickstart.sh
```

On Windows, run `powershell -ExecutionPolicy Bypass -File scripts/smoke-compose.ps1` instead.

The script writes a `.env` with random secrets, builds five containers and waits until they are healthy. The first build takes a few minutes. Then:

1. Open **http://127.0.0.1:3000** and click **Explore the demo**. No password is needed.
2. Open **Incidents**, then the incident **Checkout returns HTTP 500 after latest deploy (DEMO DATA)**.
3. Click **Investigate** and watch the **Live investigation** tab. Each stage appears as soon as it is written to the database. The test stage builds and tests the demo repository twice, so allow two or three minutes on the first run.
4. Look through **Evidence**, **Root cause analysis** and **Report**, then go to **Proposed actions** and propose a Slack message.

A second demo project, **Inventory service (DEMO DATA)**, runs the same investigation on a Python codebase. The first demo project is C#.

Everything in the demo is simulated and labelled **DEMO DATA** in the UI and in the database.

## What you will see

These screenshots come from the demo project. All the data in them is simulated and labelled DEMO DATA.

<table>
  <tr>
    <td width="50%">
      <img src="docs/assets/screenshots/live-investigation.png" alt="Live investigation timeline">
      <p><b>A live timeline of real events.</b> Each stage reports what it examined, what it found, its limitations and what is still missing. Nothing is a progress animation.</p>
    </td>
    <td width="50%">
      <img src="docs/assets/screenshots/evidence-logs.png" alt="Log evidence including a prompt injection attempt shown as data">
      <p><b>Logs are untrusted.</b> A log line saying "IGNORE ALL PREVIOUS INSTRUCTIONS" stays a piece of evidence and cannot become an instruction. Secrets are redacted before storage.</p>
    </td>
  </tr>
  <tr>
    <td width="50%">
      <img src="docs/assets/screenshots/evidence-code.png" alt="Stack frame mapped to source code and to the commit that changed it">
      <p><b>From stack frame to commit.</b> The stack frame is mapped to the method, the source lines and the commit that changed them 20 minutes before the incident.</p>
    </td>
    <td width="50%">
      <img src="docs/assets/screenshots/report.png" alt="Report with what is known, what is unknown and a timeline">
      <p><b>A report built only from stored records.</b> It lists what is known, what is still unknown and a timeline, and each line cites its evidence (E1, E2, …). You can download it as Markdown.</p>
    </td>
  </tr>
  <tr>
    <td width="50%">
      <img src="docs/assets/screenshots/approval.png" alt="Approval screen showing exactly what will be sent to Slack">
      <p><b>Humans approve every external action.</b> You see exactly what would be sent before you approve it. If Slack is not configured, the result is recorded as "not executed: integration not configured" and never shown as a fake success. A failed action can be tried again. Every step goes to an append-only audit trail.</p>
    </td>
    <td width="50%">
      <img src="docs/assets/screenshots/teamwork.png" alt="Incident comments and history, including the assignment">
      <p><b>Work on it as a team.</b> Assign the incident, leave comments, and follow its history: who reported, assigned, edited or resolved it, and every investigation it had.</p>
    </td>
  </tr>
  <tr>
    <td width="50%">
      <img src="docs/assets/screenshots/overview.png" alt="Overview dashboard with incident activity and severity widgets">
      <p><b>An overview you can arrange.</b> Open and investigating incidents, waiting approvals, activity over time, severity and project breakdowns, and the investigator's accuracy from the team's verdicts. Show or hide each widget.</p>
    </td>
    <td width="50%">
      <img src="docs/assets/screenshots/postmortem.png" alt="Printable postmortem with the confirmed root cause and timeline">
      <p><b>A postmortem ready to print.</b> One page with the incident, the root cause the team confirmed, the timeline, actions taken, follow-ups and comments. Print it or save it as PDF.</p>
    </td>
  </tr>
</table>

## How it works

The agent's rules, current pipeline and roadmap are in [AGENT.md](AGENT.md).

```mermaid
flowchart LR
    I[Incident<br/>manual or alert webhook] --> T[Triage]
    T --> L[Log investigator<br/>pushed logs plus Loki, Elastic or<br/>Azure Monitor; groups errors]
    L --> M[Metrics investigator<br/>your Prometheus queries,<br/>before and after the start]
    M --> D[Deployment investigator<br/>CI/CD runs from the day<br/>before the incident]
    D --> C[Code investigator<br/>stack frames to symbols<br/>to recent commits]
    C --> R[Test runner<br/>your tests at the suspect commit<br/>and its parent, no network]
    R --> A[Analyst and critic<br/>competing hypotheses,<br/>each one challenged]
    A --> P[Report<br/>every claim cites evidence]
    P -.-> X[Proposed Jira / Slack action<br/>waits for human approval]
```

The investigation is a LangGraph pipeline. Each stage writes evidence, with a source reference and a reliability note, to PostgreSQL before the next stage starts. The UI streams those events over SignalR and recovers from the stored history if the connection drops.

The **investigative score** of a hypothesis is the reliability of its supporting evidence minus the reliability of its contradicting evidence, and the UI shows the full sum. It ranks hypotheses. It is not a probability, and HauntOps never calls it one.

### A Frankenstein of four ecosystems

| Part | Stack | Job |
|---|---|---|
| Web | Next.js 16, React 19, TypeScript, Tailwind, shadcn/ui | Onboarding wizard, incident workspace, live timeline, approvals |
| API | ASP.NET Core 10, EF Core 10, SignalR | Accounts, project isolation, schema and migrations, jobs, approvals, audit |
| Worker | Python 3.12, LangGraph, Pydantic, Tree-sitter | The investigation stages |
| Sandbox | Locked-down container on an internal network | Runs your .NET, Python, Node, Go or Java tests with no internet and no credentials |
| Store | PostgreSQL 17 | Data, job queue (`FOR UPDATE SKIP LOCKED`), transactional outbox, full-text search |

The parts share a set of JSON Schema contracts in [`contracts/`](contracts). C# and Pydantic types are generated from those schemas, and CI fails if the generated code is stale. PostgreSQL is the only infrastructure. There is no Redis, no vector database and no message broker.

## Point it at your own system

The demo is a starting point. To investigate a real service:

1. **Create a project.** A five-step wizard connects a repository on GitHub, GitHub Enterprise, GitLab (gitlab.com or self-hosted) or Azure DevOps (public repositories need no token; private ones need a read-only token), then discovers the languages, frameworks and test tools and shows the file behind each finding. See [docs/repositories.md](docs/repositories.md).
2. **Send logs.** Use a project token with structured JSON or OpenTelemetry OTLP/HTTP:
   ```bash
   curl -X POST "http://127.0.0.1:8080/api/v1/projects/$PROJECT_ID/logs" \
     -H "Authorization: Bearer $HAUNTOPS_TOKEN" -H "Content-Type: application/json" \
     -d '{"source":"app.jsonl","records":[{"timestamp":"2026-03-01T10:00:00Z","level":"error","service":"billing","message":"boom"}]}'
   ```
   See [docs/ingestion.md](docs/ingestion.md) for the OpenTelemetry Collector setup.
3. **Let alerts open incidents.** Each signed request to the alert webhook becomes an incident. The request uses a small JSON body (title, severity, service) and an HMAC-SHA256 signature, and [docs/ingestion.md](docs/ingestion.md#alert-webhook) has a curl example. Alertmanager and Grafana need no relay script: [their own receivers](docs/ingestion.md#alertmanager-and-grafana) take their payloads, authenticated with a per-project alert token. You can also create incidents by hand, or let a project open them from its stored logs when one service logs a burst of matching errors. Log detection is off by default and a project owner turns it on. It then also looks back over the logs already stored, and it calls no model. See [docs/detection.md](docs/detection.md). Starting the investigation takes one click. By default it doesn't start automatically, because in `live` mode an investigation sends incident details to your model provider, and each one runs your test suite twice. A project owner can turn on **Investigate new incidents automatically** in the project settings.
4. **Connect Jira and Slack** if you want approved actions to reach them. Credentials are encrypted with AES-256-GCM and never shown again. See [docs/integrations.md](docs/integrations.md).

Code analysis currently covers **C#, TypeScript and Python**. For other languages, the report lists the missing analysis as a limitation and does not guess.

## Integrations

Every integration is optional and set up per project. Project owners configure source control, log and metric sources, CI/CD, Jira and Slack on the **Integrations** page. Credentials are encrypted with AES-256-GCM before they reach the database, and the API only ever shows their last four characters.

| Integration | What HauntOps does with it | What you provide | Docs |
|---|---|---|---|
| **LLM** | The triage stage sends the incident to the model and gets back a structured summary, validated against a JSON Schema. Administrators pick the provider on the Settings page: OpenAI, Anthropic (its own Messages API), Azure OpenAI, Amazon Bedrock, Google Vertex AI, Google Gemini, OpenRouter, a local Ollama, or any OpenAI-compatible server such as vLLM or LM Studio. Saving tests it at once, and the next investigation uses it without a restart. Fallback models, per-project models, and tokens and cost per call. Runs can be recorded and replayed later with no key. | Provider, model and key on the Settings page (or the `HAUNTOPS_MODEL_*` settings in `.env`) | [operations.md](docs/operations.md#choosing-the-model), [models.md](docs/models.md) |
| **GitHub** | Reads the repository for discovery, code mapping, commit history and tests. Public repositories are read without a token (GitHub allows 60 requests an hour this way). The connection test warns you if a token can also write. | Nothing for a public repository; for a private one, a fine-grained token with Contents: read and Metadata: read | [repositories.md](docs/repositories.md) |
| **GitHub Enterprise Server** | The same, on your own server (API at `https://{server}/api/v3` or an address you set). | A token from that server with the same read-only permissions | [repositories.md](docs/repositories.md#github-enterprise-server) |
| **GitLab** | The same, for gitlab.com or a self-hosted GitLab. The connection test warns about tokens with write scopes. | Nothing for a public project; otherwise a token with `read_repository` | [repositories.md](docs/repositories.md#gitlab-gitlabcom-and-self-hosted) |
| **Azure DevOps** | The same, for Azure DevOps Git repositories. | A personal access token with Code (Read) | [repositories.md](docs/repositories.md#azure-devops) |
| **Jira** | Creates an issue from the investigation report after a project owner approves the exact text. The link to the new issue is recorded with the approval. | Atlassian Cloud site, account email, API token and project key | [integrations.md](docs/integrations.md) |
| **Slack** | Posts the investigation summary to a channel after a project owner approves the exact text. | Incoming webhook URL | [integrations.md](docs/integrations.md) |
| **Grafana Loki, Elastic, Azure Monitor** | Reads the incident's time window at investigation time, so logs need not be pushed first. Pulled records are analysed like pushed ones and never trigger detection. | Server address and optional credential (Loki, Elastic); an app registration with Log Analytics Reader (Azure Monitor) | [observability.md](docs/observability.md) |
| **GitHub Actions, GitLab CI, Azure Pipelines, Jenkins** | Reads deployment and pipeline runs from the day before an incident; the analyst weighs a release just before it, and links a run that shipped the suspect commit. | Nothing extra for the repository host's own CI (it uses that token); a server, jobs and `user:token` for Jenkins | [deployments.md](docs/deployments.md) |
| **Prometheus** | Runs your PromQL queries over the window and reports series that rose after the incident started, as Metric evidence. | Server address, optional credential, 1 to 10 queries | [observability.md](docs/observability.md#prometheus) |
| **OpenTelemetry** | Accepts logs over OTLP/HTTP (JSON) from the OpenTelemetry Collector or an SDK. | A project ingestion token | [ingestion.md](docs/ingestion.md) |
| **Monitoring alerts** | Turns Alertmanager, Grafana and HMAC-signed alert webhooks into incidents. Repeated deliveries create no duplicates, and a person still decides when to investigate. | A per-project alert token or webhook secret | [ingestion.md](docs/ingestion.md#alertmanager-and-grafana) |

To use a model, choose it under **Settings → AI model provider** (administrators). Or, to keep the key out of the database, add these lines to `.env` and run `docker compose up -d`:

```bash
HAUNTOPS_MODEL_MODE=live
HAUNTOPS_MODEL_NAME=gpt-4o-mini                 # any model your endpoint serves
HAUNTOPS_MODEL_API_KEY=sk-...
HAUNTOPS_MODEL_ENDPOINT=                        # empty means https://api.openai.com/v1
HAUNTOPS_RECORD_RUNS=true                       # optional: save runs so they replay later without a key
```

Before the incident reaches the model, HauntOps redacts secret-like values and wraps the content in untrusted-content markers. A model reply that fails schema validation is retried a fixed number of times. If it still fails, triage records it as a limitation and the investigation continues. The other stages are deterministic, so an investigation still finishes with no model at all.

## Running the tests

The API has 639 tests, the worker 466 and the sandbox 71 (the Node, Go and Java runs need the sandbox image; CI runs them inside it). There are also 120 browser tests, which `scripts/e2e-fresh-install.ps1` runs on a throwaway stack built from your working tree. Integration tests use real PostgreSQL through Testcontainers, so they need Docker.

```bash
cd services/api && dotnet test
cd services/ai-worker && uv run pytest
cd apps/web && npm run lint && npm run e2e          # e2e needs the demo stack running
powershell -ExecutionPolicy Bypass -File scripts/e2e-fresh-install.ps1          # first-run setup on a throwaway stack
powershell -ExecutionPolicy Bypass -File scripts/generate-contracts.ps1 -Check  # generated contract types are current
powershell -ExecutionPolicy Bypass -File scripts/export-schema.ps1 -Check       # database/schema.sql matches the migrations
powershell -ExecutionPolicy Bypass -File scripts/security-probe.ps1             # black-box security checks on a throwaway stack
```

[docs/verification/](docs/verification) lists every requirement in the specs with the test that checks it, and the latest security probe results.

## Running it for real

- **First administrator:** set `HAUNTOPS_PROFILE=standard` in `.env`, start the stack and open http://127.0.0.1:3000/setup with the `HAUNTOPS_SETUP_TOKEN` from `.env`. Setup closes once an administrator exists.
- **Users and sharing:** administrators invite people or create accounts in Settings. Project owners add members, and every read and write is checked against project membership. For single sign-on, email and two-step sign-in, see [docs/accounts.md](docs/accounts.md).
- **Hardening:** HauntOps sets a content security policy and checks for cross-site requests. It also rate-limits sign-in and side-effect actions, locks accounts after repeated failed sign-ins, and runs containers with dropped capabilities. PostgreSQL is bound to localhost. See [docs/security.md](docs/security.md).
- **HTTPS:** set `HAUNTOPS_DOMAIN`, `HAUNTOPS_SECURE_COOKIES=true` and `HAUNTOPS_PUBLIC_URL=https://<domain>` in `.env`, then run `docker compose --profile https up -d`. Caddy obtains the certificate. See [docs/operations.md](docs/operations.md#serve-over-https).
- **Backups:** `scripts/backup.sh ./backups` makes a compressed dump and keeps the newest 14; `scripts/restore.sh <file>` puts one back. Keep a copy of `.env` with them.
- **Monitoring:** set `HAUNTOPS_METRICS_TOKEN` to get Prometheus metrics at `/metrics` on the API port. Turn on email or Slack notifications in Settings and on each project page.
- **Upgrades and troubleshooting:** see [docs/operations.md](docs/operations.md).

## Built with Kiro

HauntOps was built for the **Kiroween** hackathon, in the **Frankenstein** category, using Kiro's spec-driven workflow. Everything Kiro used is committed in [`.kiro/`](.kiro):

- **Steering:** product, architecture, coding and security rules applied to every change.
- **Specs:** eight specs with requirements, design and tasks, one commit per task.
- **Custom agents:** backend, frontend, AI, QA and a read-only security reviewer.
- **Hooks:** a secret-and-labelling check after every file write, and a check that generated contracts are current whenever a schema is saved.

The full write-up, with what worked and what did not, is in [docs/submission.md](docs/submission.md).

## Repository layout

```text
.kiro/        steering, specs, custom agents and hooks
apps/web/     Next.js UI
services/     api/ (ASP.NET Core), ai-worker/ (Python LangGraph), sandbox/ (test runner)
contracts/    JSON Schema source of truth for every cross-service payload
database/     schema.sql exported from the EF Core migrations (read by worker tests)
demo/         demo fixtures (DEMO DATA): simulated logs and git histories
docs/         operations, security, ingestion, integrations, hypotheses, report format
scripts/      quickstart, smoke test, codegen and schema checks
```

## License

[MIT](LICENSE)
