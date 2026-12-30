# Features

Everything HauntOps does today. The [README](../README.md) has the short version.

## Investigation
- **One-click investigation.** It reads your logs and metrics, maps stack frames to source code and to the commits that changed them, runs your tests before and after the suspect commit, and writes a report. You can also let it start by itself (see Incidents below).
- **A live timeline.** Each stage appears in the UI as soon as it is stored. The timeline recovers from stored history if the connection drops, and you can cancel a running investigation.
- **Competing hypotheses, each one challenged.** A critic stage tests every explanation. The investigative score is arithmetic over evidence you can open, never presented as a probability.
- **Your own tests in a sandbox.** .NET, pytest, Jest, Vitest, Mocha, Go, Maven or Gradle tests run at the suspect commit and at its parent, in a locked-down container with no internet and no credentials. Dependencies come from offline caches built into the image.
- **Evidence for every claim.** The report cites stored evidence (E1, E2, …) and lists what is still unknown. You can download it as Markdown or open a printable postmortem to print or save as PDF.
- **Verdicts on hypotheses.** People mark which hypothesis was the real cause. The Overview tracks the investigator's accuracy: how often the cause was ranked first or in the top three.
- **Works with no model.** Only triage uses a model, and the other stages are deterministic. The demo calls no model: triage says so, and the investigation carries on.

## Incidents
- **Many ways in.** Open incidents by hand, from HMAC-signed webhooks, or from Alertmanager and Grafana receivers. Optional detection opens them from bursts of errors in stored logs. Repeated alert deliveries are de-duplicated, and a resolved alert resolves its incident.
- **Auto-investigate.** Optional per project, off by default: every new incident starts an investigation within about 15 seconds, up to a limit of 3 at once that owners can change.
- **Teamwork.** Incidents have assignees, comments, severity and status. Every incident keeps a history of who reported, edited, assigned, resolved or reopened it, and when, along with every investigation it had.
- **Find things fast.** Filter incidents by project, service, status, severity, source, assignee and creation date. Full-text search covers incidents and evidence.
- **Overview dashboard.** Widgets you can show or hide: needs attention, incident activity, unresolved by severity and by project, recent and recently resolved incidents, agent activity, and investigator accuracy.

## Actions and integrations
- **A person approves every Jira issue and Slack summary.** A project can require two. The text can be edited first, which clears earlier approvals. Jira issues and Slack messages show the exact text before approval. Failures are recorded honestly, and an owner can try again with the same content.
- **Pick your model provider.** Choose it in Settings: OpenAI, Anthropic, Azure OpenAI, Amazon Bedrock, Google Vertex AI, Google Gemini, OpenRouter, Ollama, or any OpenAI-compatible server. Saving tests it, and the next investigation uses it without a restart. Add fallback models, let projects pick their own, and see tokens and cost per model and project ([models.md](models.md)).
- **GitHub, GitHub Enterprise, GitLab and Azure DevOps.** Public repositories need no token; private ones need a read-only token. Self-hosted GitLab and GitHub Enterprise servers work too. A discovery step finds the languages, frameworks and test tools, and shows the file behind each finding.
- **Log ingestion.** Send structured JSON or OpenTelemetry OTLP/HTTP, gzip, deflate or Brotli compressed. Records are stored as received; secret-like values are redacted whenever they are shown, used as evidence or sent to a model. Old logs are deleted after a retention period you set.
- **Log search.** Search a project's stored logs by text, service, level and time, or open them around an incident's start.
- **Deployment records.** Runs from GitHub Actions, GitLab CI, Azure Pipelines or Jenkins show what was released before the incident, and the analyst weighs them.
- **Logs and metrics where they already are.** Investigations read Grafana Loki, Elastic and Azure Monitor for the incident's window, and run your Prometheus queries to see which metrics rose when it started.

## Security and operations
- **Scripts and exports.** Personal API keys (read-only or read-and-write), CSV and JSON exports of incidents and audit trails, and report text you can edit with every version kept ([api.md](api.md)).
- **Logs stay data.** Log text is treated as untrusted. Prompt injection inside a log stays evidence and never becomes an instruction to the model.
- **Project isolation and roles.** Every read and write is checked against project membership. Projects have owners and members, and administrators manage the installation.
- **Account protection.** Accounts lock after repeated failed sign-ins. Users can sign out everywhere, and administrators can disable accounts or force a password change.
- **Single sign-on, two-step sign-in and invitations.** OpenID Connect with any standard provider, authenticator-app codes with recovery codes, password reset and email change by email (or by a link an administrator passes on), and invitations. Administrators can look after every project. See [accounts.md](accounts.md).
- **Encrypted credentials.** Credentials are encrypted with AES-256-GCM and only their last four characters are ever shown. The encryption key can be rotated.
- **Hardening and audit.** A content security policy, cross-site request checks, rate limits and containers with dropped capabilities. An append-only audit trail and a system status page are available to administrators.
- **Notifications, metrics, HTTPS and backups.** A notification bell (with browser notifications) for finished investigations, waiting approvals and failed jobs, plus optional email and Slack. Prometheus metrics, an HTTPS profile with automatic certificates, and backup and restore scripts that CI tests on every change. See [operations.md](operations.md).
- **Self-hosted and simple.** Docker Compose with PostgreSQL as the only infrastructure: no Redis, no vector database, no message broker.
