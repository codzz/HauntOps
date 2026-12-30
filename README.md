<p align="center">
  <img src="docs/assets/hauntops-logo.png" alt="HauntOps" width="520">
</p>

<p align="center">
  <b>Investigates production incidents using evidence you can inspect, and checks its hypotheses against your own tests.</b><br>
  Open source and self-hosted. It connects logs, stack traces, code, commits and test results.
</p>

<p align="center">
  <a href="https://hauntops.codzz.com/">Website</a> ·
  <a href="https://3000-agrlpzzhzdldl7isxk7zr3c6a4.instabox.tech/">Live demo</a> ·
  <a href="#try-it-in-five-minutes">Try it</a> ·
  <a href="#features">Features</a> ·
  <a href="#how-it-differs">How it differs</a> ·
  <a href="#what-you-will-see">Screenshots</a> ·
  <a href="#how-it-works">How it works</a> ·
  <a href="#point-it-at-your-own-system">Use your own system</a>
</p>

<p align="center">
  <a href="https://github.com/codzz/HauntOps/actions/workflows/ci.yml"><img alt="CI" src="https://github.com/codzz/HauntOps/actions/workflows/ci.yml/badge.svg?branch=main"></a>
  <a href="https://github.com/codzz/HauntOps/releases/latest"><img alt="Latest release" src="https://img.shields.io/github/v/release/codzz/HauntOps"></a>
  <img alt="License: MIT" src="https://img.shields.io/badge/license-MIT-green">
  <img alt="Self-hosted" src="https://img.shields.io/badge/self--hosted-Docker%20Compose-blue">
  <img alt="No API key needed" src="https://img.shields.io/badge/demo-no%20API%20key%20needed-brightgreen">
</p>

<p align="center">
  <img src="docs/assets/demo.gif" alt="Demo with simulated data: opening a checkout incident, starting the investigation, the live timeline filling in, the stack frame mapped to a commit, the tests failing at that commit and passing at its parent, the ranked hypotheses, and the report" width="900">
  <br><sub>The demo project, with simulated data. Only the wait for the tests is sped up. A first run on your own machine takes two or three minutes.</sub>
</p>

<p align="center">
  <b><a href="https://3000-agrlpzzhzdldl7isxk7zr3c6a4.instabox.tech/">Try the live demo</a></b> (nothing to install) &nbsp;·&nbsp; <b><a href="#try-it-in-five-minutes">Run it locally</a></b> (Docker, no API key)
</p>

---

- **Evidence behind every claim.** Each claim in the report links to a stored piece of evidence. When evidence is missing, the report says so.
- **Checked against your code.** Your own test suite runs at the suspect commit and at its parent, in a sandbox with no internet access and no credentials. A hypothesis the tests contradict loses score.
- **People stay in control.** HauntOps never touches production, and it creates Jira issues and posts findings to Slack only after a person approves the exact text.

An alert from your monitoring tool opens an incident, or you open one by hand, and one click starts the investigation. Only triage uses a model; every other stage is deterministic, so an investigation still finishes with no model at all.

**[Open the live demo](https://3000-agrlpzzhzdldl7isxk7zr3c6a4.instabox.tech/)** and click **Explore the demo**. It runs on a free machine that sleeps when nobody is using it, so the first page can take up to a minute, and it is sometimes offline for a while after heavy use. Everyone shares one demo account, so don't enter real credentials or data. [What to try, step by step](#test-the-live-demo).

**Run it yourself** (Docker only; no account, API key or model):

```bash
git clone https://github.com/codzz/HauntOps.git && cd HauntOps && ./scripts/quickstart.sh
```

Then open http://127.0.0.1:3000 and click **Explore the demo**. On Windows, run `powershell -ExecutionPolicy Bypass -File scripts/smoke-compose.ps1` instead of the script. [Step-by-step walkthrough](#try-it-in-five-minutes). To download ready-made images instead of building them, [install with Docker](#install-with-docker).

If HauntOps is useful to you, a star helps other people find it. Questions and ideas are welcome in [Discussions](https://github.com/codzz/HauntOps/discussions), and [CONTRIBUTING.md](CONTRIBUTING.md) explains how to help.

<p align="center">
  <img src="docs/assets/screenshots/root-cause.png" alt="Root cause analysis: ranked hypotheses, each with its investigative score worked out from the evidence behind it" width="900">
  <br><sub>Ranked hypotheses. The score is arithmetic over evidence you can open, not a confidence percentage.</sub>
</p>

## Who this is for

- **For** teams that already have a repository and tests, in .NET, Python, Node, Go or Java, and want root-cause work checked against their own code, without adopting a Kubernetes-first tool.
- **For** teams that want to keep logs and code on their own machines, and choose their own model provider or none.
- **Not for** anyone who wants an agent to change production unattended. HauntOps only reads, runs tests in a sandbox, and proposes; people approve.

## Features

- **One-click investigation.** It reads the incident window's logs and metrics, maps stack frames to source and to the commits that changed them, and writes a report with competing hypotheses, each one challenged by a critic stage.
- **Your own tests in a sandbox.** .NET, pytest, Jest, Vitest, Mocha, Go, Maven or Gradle tests run at the suspect commit and at its parent, in a locked-down container with no internet and no credentials.
- **Evidence for every claim.** The report cites stored evidence (E1, E2, …), lists what is still unknown, and ranks hypotheses by a score that is arithmetic over that evidence, never a probability.
- **A person approves every proposed action.** Jira issues and Slack messages show the exact text before approval, and every step goes to an append-only audit trail. Short notifications, such as "investigation finished", are sent without approval once you turn them on.
- **Self-hosted, any model or none.** Docker Compose with PostgreSQL as the only infrastructure. Pick OpenAI, Anthropic, Azure OpenAI, Bedrock, Vertex AI, Gemini, OpenRouter, Ollama or any OpenAI-compatible server, or run with no model.

Alert receivers, log and metric sources, CI/CD records, teamwork, single sign-on and the rest are listed in [docs/features.md](docs/features.md).

## How it differs

| Project | Main focus | Runs your tests at the suspect commit | Needs Kubernetes | Works with no model |
|---|---|---|---|---|
| **HauntOps** | Investigates an incident from logs, code, commits and your own tests | Yes | No | Yes |
| [K8sGPT](https://github.com/k8sgpt-ai/k8sgpt) | Scans a cluster with built-in analyzers and explains what they flag | No | Yes | Yes (analyzers only) |
| [HolmesGPT](https://github.com/HolmesGPT/holmesgpt) | Investigates incidents across Kubernetes, VMs, cloud services and databases | No | No | No |
| [kagent](https://github.com/kagent-dev/kagent) | A Kubernetes-native framework for agents you write yourself | No | Yes | No |
| [Aurora](https://github.com/Arvo-AI/aurora) | Agentic root-cause analysis across AWS, Azure, GCP and Kubernetes | No | No | No |

Based on each project's README and documentation as of December 2026. If something here is wrong or out of date, [open an issue](https://github.com/codzz/HauntOps/issues) and it will be corrected.

## Test the live demo

Nothing to install. It takes about five minutes.

1. Open the [live demo](https://3000-agrlpzzhzdldl7isxk7zr3c6a4.instabox.tech/). If it was asleep, wait up to a minute and reload.
2. Click **Explore the demo**. No password is needed.
3. Open **Incidents**, then **Checkout returns HTTP 500 after latest deploy (DEMO DATA)**.
4. Click **Investigate** (or **Investigate again** if another visitor already ran it) and watch the **Live investigation** tab. It takes about two minutes, because it builds and tests the demo repository at two commits.
5. When it says **Completed**, open **Root cause analysis**. The first hypothesis should be **Code change**, naming commit `0c2c170d7c`, with the score worked out from the evidence below it.
6. Open **Evidence** to see the logs, commits and test results behind it, and **Report** for the write-up.
7. For a Python example, do the same with **Stock reservations fail with KeyError after release (DEMO DATA)**. It finishes in under a minute.

If the page says the sandbox is offline or cooling down, the free machine has reached its time limit. Try again later, or run it yourself as described next. If something looks wrong, [open an issue](https://github.com/codzz/HauntOps/issues).

## Try it in five minutes

You need [Docker](https://docs.docker.com/get-started/get-docker/) (Engine 28 or later, with Compose 2.24 or later) and about 7 GB of disk. The demo used less than 1 GB of memory; tests of large projects need more ([details](docs/operations.md#memory)). You don't need an account, an API key or a model. The demo is fully offline.

### Install with Docker

This downloads ready-made images (about 1.6 GB) and builds nothing. You don't need a copy of this repository. It creates a folder named `hauntops` with the Compose file and a `.env` with random secrets, then starts everything.

Linux, macOS or Git Bash:

```bash
mkdir hauntops && cd hauntops
curl -fLO https://github.com/codzz/HauntOps/releases/latest/download/docker-compose.yml
(
  set -C; umask 077
  cat > .env <<EOF
POSTGRES_PASSWORD=$(openssl rand -hex 24)
HAUNTOPS_SETUP_TOKEN=$(openssl rand -hex 32)
HAUNTOPS_ENCRYPTION_KEY=$(openssl rand -base64 32)
EOF
)
docker compose up -d --wait
```

Windows (PowerShell):

```powershell
mkdir hauntops; cd hauntops
Invoke-WebRequest -UseBasicParsing https://github.com/codzz/HauntOps/releases/latest/download/docker-compose.yml -OutFile docker-compose.yml
$bytes = New-Object byte[] 88
[Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($bytes)
$hex = [BitConverter]::ToString($bytes, 0, 56).Replace("-", "").ToLower()
@(
  "POSTGRES_PASSWORD=" + $hex.Substring(0, 48)
  "HAUNTOPS_SETUP_TOKEN=" + $hex.Substring(48)
  "HAUNTOPS_ENCRYPTION_KEY=" + [Convert]::ToBase64String($bytes, 56, 32)
) | Out-File .env -Encoding ascii -NoClobber
docker compose up -d --wait
```

Only .NET and Python projects? From version 0.8.2 on, add `HAUNTOPS_SANDBOX=light` to `.env` before the last command and download about 1.1 GB instead of 1.6 GB ([details](docs/images.md#choose-the-sandbox)).

[docs/images.md](docs/images.md) covers settings, upgrades and removal.

### Or build it from source

```bash
git clone https://github.com/codzz/HauntOps.git
cd HauntOps
./scripts/quickstart.sh
```

On Windows, run `powershell -ExecutionPolicy Bypass -File scripts/smoke-compose.ps1` instead of the script. It writes a `.env` with random secrets and builds the images, which takes a few minutes the first time.

### Or use GitHub Codespaces

No Docker? Run it in the browser instead. It's free within your GitHub account's monthly allowance, and you can share the link while it runs ([docs/codespaces.md](docs/codespaces.md)):

[![Open in GitHub Codespaces](https://github.com/codespaces/badge.svg)](https://codespaces.new/codzz/HauntOps?quickstart=1)

### Run your first investigation

When the start command returns, five containers are running and healthy. Then:

1. Open **http://127.0.0.1:3000** and click **Explore the demo**. No password is needed.
2. Open **Incidents**, then the incident **Checkout returns HTTP 500 after latest deploy (DEMO DATA)**.
3. Click **Investigate** and watch the **Live investigation** tab. Each stage appears as soon as it is written to the database. The test stage builds and tests the demo repository twice, so allow two or three minutes on the first run.
4. Look through **Evidence**, **Root cause analysis** and **Report**, then go to **Proposed actions** and propose a Slack message.

For what each step proves and what it doesn't, read [From a production HTTP 500 to a root-cause hypothesis you can check](docs/walkthrough-http-500.md).

A second demo project, **Inventory service (DEMO DATA)**, runs the same investigation on a Python codebase. The first demo project is C#.

Everything in the demo is simulated and labelled **DEMO DATA** in the UI and in the database.

## What you will see

These screenshots come from the demo profile. All the data in them is simulated; the demo projects and their incidents are labelled DEMO DATA. The incident history in the overview was added for the picture.

<table>
  <tr>
    <td width="50%">
      <img src="docs/assets/screenshots/project-setup.png" alt="Project setup wizard on the Repository step, with the steps listed beside it">
      <p><b>Set up a project in five steps.</b> Name it, connect a repository on GitHub, GitLab or Azure DevOps with a read-only token, let discovery find its languages, tests and services, and optionally create a token for sending logs. Every step except the name can be skipped and done later.</p>
    </td>
    <td width="50%">
      <img src="docs/assets/screenshots/create-incident.png" alt="Create incident form with the project, severity, title and description filled in, and what happens next beside it">
      <p><b>Report an incident in one form.</b> Pick the project and severity, describe what happened and, if you know it, when it started: that sets which logs and changes are investigated. The side panel says whether the project starts an investigation on its own.</p>
    </td>
  </tr>
  <tr>
    <td width="50%">
      <img src="docs/assets/screenshots/live-investigation.png" alt="Live investigation timeline">
      <p><b>A live timeline of real events.</b> Each stage reports what it examined, what it found, its limitations and what is still missing. Nothing is a progress animation.</p>
    </td>
    <td width="50%">
      <img src="docs/assets/screenshots/evidence-logs.png" alt="Log evidence including a prompt injection attempt shown as data">
      <p><b>Logs are untrusted.</b> A log line saying "IGNORE ALL PREVIOUS INSTRUCTIONS" stays a piece of evidence and cannot become an instruction. Secrets are redacted from evidence, reports and log search, and before anything is sent to a model.</p>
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
      <p><b>Humans approve every proposed action.</b> You see exactly what would be sent before you approve it. If Slack is not configured, the result is recorded as "not executed: integration not configured" and never shown as a fake success. A failed action can be tried again. Every step goes to an append-only audit trail.</p>
    </td>
    <td width="50%">
      <img src="docs/assets/screenshots/teamwork.png" alt="Incident comments and history, including the assignment">
      <p><b>Work on it as a team.</b> Assign the incident, leave comments, and follow its history: who reported, assigned, edited or resolved it, and every investigation it had.</p>
    </td>
  </tr>
  <tr>
    <td width="50%">
      <img src="docs/assets/screenshots/overview.png" alt="Overview dashboard with incident activity and severity widgets">
      <p><b>An overview you can arrange.</b> Open and investigating incidents, waiting approvals, activity over the last 7, 14 or 30 days, severity and project breakdowns, and the investigator's accuracy from the team's verdicts. Show or hide each widget.</p>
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
    I[Incident<br/>manual, alert or<br/>burst of log errors] --> T[Triage]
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

HauntOps maps stack traces to code in **C#, Python, TypeScript, JavaScript, Go and Java**. For all of these except Go and Java, it also checks whether a commit changed something the failing code calls. For other languages, the report lists the missing analysis as a limitation and does not guess.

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
| **GitHub Actions, GitLab CI, Azure Pipelines, Jenkins** | Reads deployment and pipeline runs from the day before an incident; the analyst weighs a release just before it, and links a run that shipped the suspect commit. | The repository token, with read access to CI runs; for Jenkins, a server, jobs and `user:token` | [deployments.md](docs/deployments.md) |
| **Prometheus** | Runs your PromQL queries over the window and reports series that rose after the incident started, as Metric evidence. | Server address, optional credential, 1 to 10 queries | [observability.md](docs/observability.md#prometheus) |
| **OpenTelemetry** | Accepts logs over OTLP/HTTP (JSON) from the OpenTelemetry Collector or an SDK. | A project ingestion token | [ingestion.md](docs/ingestion.md) |
| **Monitoring alerts** | Turns Alertmanager, Grafana and HMAC-signed alert webhooks into incidents. Repeated deliveries create no duplicates, and a person starts the investigation unless the project investigates new incidents automatically. | A per-project alert token or webhook secret | [ingestion.md](docs/ingestion.md#alertmanager-and-grafana) |

To use a model, choose it under **Settings → AI model provider** (administrators). Or, to keep the key out of the database, add these lines to `.env` and run `docker compose up -d`:

```bash
HAUNTOPS_MODEL_MODE=live
HAUNTOPS_MODEL_NAME=gpt-4o-mini                 # any model your endpoint serves
HAUNTOPS_MODEL_API_KEY=sk-...
HAUNTOPS_MODEL_ENDPOINT=                        # empty means the provider's own address
HAUNTOPS_RECORD_RUNS=true                       # optional: save runs so they replay later without a key
```

Before the incident reaches the model, HauntOps redacts secret-like values and wraps the content in untrusted-content markers. A model reply that fails schema validation is retried a fixed number of times. If it still fails, triage records it as a limitation and the investigation continues. The other stages are deterministic, so an investigation still finishes with no model at all.

## Running the tests

The API has 842 tests, the worker 1,030 and the sandbox 122 (31 of them, mostly the .NET, Node, Go and Java runs, need the sandbox image; CI runs them inside it). There are also 138 browser tests, which `scripts/e2e-fresh-install.ps1` runs on a throwaway stack built from your working tree. Integration tests use real PostgreSQL through Testcontainers, so they need Docker.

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
- **Published images:** what each of the four images is, and how to install, upgrade and remove them. See [docs/images.md](docs/images.md).
- **Upgrades and troubleshooting:** see [docs/operations.md](docs/operations.md).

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

## Built with Kiro

*When production breaks, HauntOps hunts down the ghost, and shows you every footprint it followed.*

HauntOps was built for the **Kiroween** hackathon, in the **Frankenstein** category, using Kiro's spec-driven workflow. Everything Kiro used is committed in [`.kiro/`](.kiro):

- **Steering:** product, architecture, coding and security rules applied to every change.
- **Specs:** eight specs with requirements, design and tasks, one commit per task.
- **Custom agents:** backend, frontend, AI, QA and a read-only security reviewer.
- **Hooks:** a secret-and-labelling check after every file write, and a check that generated contracts are current whenever a schema is saved.

The full write-up, with what worked and what did not, is in [docs/submission.md](docs/submission.md).

## License

[MIT](LICENSE)
