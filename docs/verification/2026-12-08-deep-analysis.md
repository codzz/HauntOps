# Deep analysis, 2026-12-08: bugs, gaps and features worth adopting

Scope: the whole of `main` after Phase 8 (commit 1c2db63).

## Method

- **Three source reviews**, in parallel:
  - API authentication and authorization, covering all ~140 routes;
  - worker, sandbox and outbound integrations;
  - web app and business logic.
- **Two live probe runs** against a throwaway standard-profile stack:
  - the existing `scripts/security-probe.py`, 158 checks;
  - a new probe of the Phase 6–8 surfaces, 41 checks.
- **Research** into 20+ comparable products and open-source projects.

Every finding marked **confirmed** was reproduced live or checked against the code. **Suspected** findings were reasoned from the code but not run.

## Summary

- **Severity:** no Critical findings. One High (the test sandbox) and about 11 Medium. The rest are Low.
- **What held up under attack:**
  - object-level authorization: no IDOR anywhere, live or in code;
  - SQL injection, cross-site request forgery and the security headers;
  - the API-key route blocks, including path, case, encoding and method tricks;
  - access control on exports, metrics, notifications and report revisions;
  - SSRF redirect and DNS-rebinding defences;
  - archive path traversal ("zip slip") checks;
  - account tokens: hashed, single-use and tied to the session.
- **Probes:** 157 of 158 checks passed. The one failure is an outdated check: it treats `gitlab` as an unknown integration, but GitLab became real in Phase 1. The new probe passed all 39 real checks; its other two "failures" were test mistakes (titles are trimmed on save).

## 1. Bugs, ranked

### High

**H1. Test processes can outlive their run and read or tamper with later runs from other projects.** Confirmed in code; not run.
- Where: `services/sandbox/sandbox.py:379-431`, `docker-compose.yml:155-158`.
- How:
  1. The sandbox only kills the run's own process group.
  2. A test that forks and calls `setsid()` escapes it and keeps running as the uid that every later run shares.
  3. `/tmp` and `/work` live as long as the container.
  4. Any account can create a project on its own public repository and run tests. A leftover process can then copy another project's source into `/tmp` and print it in its own next run (`test_runs.output_tail`), or swap another run's test runner to fake "fails at suspect, passes at parent" evidence.
- `docs/sandbox.md:67` ("with the default of 1 there is no other run") is wrong.
- Fix:
  - Give each run its own uid, or its own PID and mount namespace (bubblewrap or nsjail), or a fresh container.
  - At minimum, kill every process of the sandbox uid and wipe `/tmp` and stray `/work` entries before the slot is released.

### Medium

| # | Finding | Status | Where | Fix |
|---|---|---|---|---|
| M1 | Open redirect after sign-in: `/login?next=%2F%09%2Fevil.example` passes the prefix checks, and the browser resolves it to `https://evil.example` (the tab is stripped). Contradicts `docs/security.md:27`. | confirmed (run) | `apps/web/src/app/login/page.tsx:21-25` | Parse with `new URL(next, location.origin)` and keep it only if the origin matches. Reject control characters. Same change in `OidcSignIn.SafePath`. |
| M2 | Anyone can block sign-in for every user. The `auth` limit is keyed by client address, and every browser request reaches the API from the web container's address. Anonymous `forgot-password` calls through the web origin used up the budget, and a real user's sign-in got 429. | confirmed (run) | `Program.cs:139-141`, no `UseForwardedHeaders` | Forward the client IP from the web proxy, with `ForwardedHeaders` and `KnownProxies`. Partition anonymous auth by IP plus email. Give forgot-password its own bucket. |
| M3 | A co-owner, or someone holding an owner's write API key, can point the GitHub Enterprise `apiBase` at any public host without re-entering the token. The connection test and every later investigation then send `Authorization: Bearer <token>` there. | confirmed (code) | `Integrations/IntegrationEndpoints.cs:61-68, 164-165, 227-232` | Require the `apiBase` host to equal the repository host (as `SameHostApiBase` already does). Add GitHub, and Jira `siteUrl`/`email`, to the "credential never follows a new server" rule. |
| M4 | Redaction misses the most common secret formats: `DB_PASSWORD=…`, JSON `"password": "…"`, `Authorization: Basic …`, `xoxb-`, `sk-`, `github_pat_`, `glpat-`, Slack webhook URLs, Azure `AccountKey=`. They reach evidence, stored test output and the live model. Contradicts `docs/security.md:76`. | confirmed (run) | `services/ai-worker/hauntops_worker/safety.py:7-21` | Broaden the key pattern (prefixes, quoted JSON keys) and add value patterns. Turn the cases above into tests. |
| M5 | An approved action goes to the integration as it is now, not the destination the approver saw. An owner can change the Slack webhook or Jira site between the proposal and the approval; retry also re-sends to the current one. | confirmed (code) | `Approvals/ApprovalEndpoints.cs:82-88`, `ActionExecutor.cs:32,62-82` | Store the integration id and a fingerprint on the approval. Refuse with NotExecuted if it changed. |
| M6 | An approval can stay "Approved" for ever with nothing sent and no audit entry. The claim commits on its own; a client disconnect, or Jira answering 201 with a body that isn't JSON, throws afterwards, and no path leaves Approved. | confirmed (code) | `ApprovalEndpoints.cs:148-156`, `ActionExecutor.cs:84-88` | Claim, event and audit in one transaction, with `CancellationToken.None` after the claim. Catch every exception as ExecutionFailed. Let retry pick up stale Approved rows. |
| M7 | "Must change password" is enforced only in the web UI. A user on a temporary password created a project and a write API key valid for 365 days without changing it. | confirmed (run) | `AccountEndpoints.cs:125,203` (flag never read) | An endpoint filter answering 403 to everything except me, password and logout while the flag is set. No API keys while it's set. |
| M8 | With more than one worker, a discovery that takes over 60 s is re-claimed and fails for good ("Worker stopped responding"). Discovery has no lease heartbeat. | confirmed (code) | `ai-worker/hauntops_worker/main.py:194-204` | Wrap `process_discovery` in the job heartbeat. |
| M9 | The default time limits can kill an investigation after its expensive work is done. Two sandbox runs of up to 240 s each, plus model calls, can pass the 600 s job limit; the analyst stage then dead-letters the job with no report. | confirmed (code) | `processor.py:169-170`, `config.py:31,46` | Treat the deadline as soft for the analyst and report stages, and pass the remaining budget to the sandbox client. Or raise the default. |
| M10 | The worker connects to a dual-stack host over IPv6. It sorts addresses as text and uses only the first, so self-hosted GitLab, Loki and the others fail on IPv4-only Docker while the API's Test button passes. | confirmed (code) | `ai-worker/hauntops_worker/net/guard.py:63-64,87` | Keep getaddrinfo's order and try each checked address in turn. Same in the .NET `ConnectCallback`. |
| M11 | Racing proposals create duplicate pending approvals, so one action can be sent twice. The check-then-insert has no unique index. | confirmed (code) | `ApprovalEndpoints.cs:70-71` | Partial unique index on `(incident_id, action_type) WHERE status = 'Pending'`; return 409. |

### Low (each checked against the code unless marked)

- **Accounts:**
  - Login time reveals whether an account exists: unknown emails run PBKDF2 twice, SSO-only accounts fail instantly.
  - Single sign-on skips a linked account's own two-step code.
  - Without SMTP, a user can claim any unused email and receive that person's project invitations (and later auto-link to their SSO identity).
  - The member-add answer reveals whether an email has an account, and it has no rate limit.
  - Changing an email as admin doesn't invalidate reset links already sent.
  - Disabling a user doesn't revoke their API keys (re-enabling restores them).
  - Invitations keep admin rights after the inviter is demoted.
  - The invitation `role` accepts undefined integer values.
- **API keys:** a write key or stolen session can create ingestion tokens, rotate alert tokens and webhook secrets, add owners or delete projects. Session clean-up doesn't undo those. Consider blocking keys from credential-minting and membership routes.
- **Realtime:**
  - The live-update hub's WebSocket handshake is a GET, so the cross-site check doesn't cover it and there's no Origin check. A same-site page could connect with the user's cookie. Suspected; it still needs investigation ids.
  - Joining a hub group can race with removal from the project.
- **Ingestion:**
  - The webhook and ingest rate buckets are spent before authentication.
  - The webhook delivery id isn't signed, so a captured body can be replayed within 5 minutes.
  - Log ingestion and detection settings accept any Content-Type.
- **Races:**
  - A start-investigation can undo a simultaneous resolve; there are no concurrency tokens.
  - An assignee can be set to someone being removed from the project at that moment.
- **Lists and storage:**
  - Comments and history silently drop entries past 500.
  - Report revisions grow without limit and aren't paged.
- **Operations:**
  - A cancelled investigation shows as Failed and can be "retried" from Operations.
  - CSV exports hide truncation (it's in a header only), and failed exports download as error files.
- **Worker:**
  - The heartbeat thread never reconnects after a dropped database connection, so a second worker can duplicate the job.
  - Test output is redacted after it is cut, so a private key whose BEGIN line was cut off stays visible. Failed-test names and evidence metadata aren't redacted.
  - The downloadable Markdown report doesn't escape untrusted text, so a log line can embed a remote image.
  - The worker and the sandbox use different archive limits (50,000/400 MB against 20,000/300 MB), so mid-size monorepos are analysed but every test run is refused.
  - Uncounted symlink entries in a tarball can exhaust worker memory. Suspected.
- **Outbound guard:** NAT64 (`64:ff9b::/96`) and 6to4 (`2002::/16`) addresses aren't decoded and checked; this only matters on such networks.
- **Demo profile:** the shared passwordless demo user can create API keys, sign everyone out, switch the model profile and turn on auto-investigate. Block these for demo users.

## 2. What is missing (product gaps)

These go beyond the deferred minors listed per phase and the "Not done" rows in `docs/verification/gaps.md`.

- **Data sources users expect**, ranked by how often comparable tools have them:
  1. Kubernetes (pods, events, rollouts)
  2. Datadog
  3. PagerDuty (trigger and write-back)
  4. Microsoft Teams
  5. Opsgenie / Jira Service Management
  6. AWS CloudWatch
  7. Sentry
  8. ServiceNow
  9. Tempo/Jaeger traces
  10. Splunk
  11. New Relic
  12. Argo CD/Flux
  13. Confluence/Notion
- **Incident response around the investigation:** chat-ops (a Slack bot with slash commands and in-thread approvals), a timeline captured from chat, postmortem templates with action items synced to Jira, a service catalog with owners and dependencies, status pages, on-call schedules.
- **Noise control:** alert fingerprinting, grouping and correlation. Today every alert can become its own incident and investigation.
- **AI quality and trust:**
  - an evaluation harness with recorded incidents and expected root causes, so model profiles can be compared on accuracy as well as cost;
  - a verification pass that may only lower confidence, and an explicit "inconclusive" answer;
  - masking of identifiers before model calls.
- **Agent interfaces:** an MCP server, so external agents can read incidents and start investigations with API keys. An MCP client, so a project can add read-only tools (Datadog, Sentry, CloudWatch MCP servers) without a connector for each.

## 3. Features worth adopting, ranked by value for effort

Effort: S small, M medium, L large.

| # | Feature | Seen in | Fit in HauntOps | Effort |
|---|---|---|---|---|
| 1 | Similar past incidents with semantic search and "instant recall" gates | RunLore, Rootly, PagerDuty agent memory, Komodor | Upgrade today's full-text "similar incidents" with pgvector embeddings of finished reports (keep full-text in replay mode). Show "looks like INC-142, fixed by…" before the investigation finishes. | M |
| 2 | Calibrated confidence and "inconclusive" | RunLore, Grafana | A worker verification step that can only lower hypothesis scores. Below a threshold the report says inconclusive and lists next queries. | S |
| 3 | MCP server | k8sgpt, SigNoz, mcp-grafana (Apache-2.0) | Tools such as `list_incidents`, `get_report`, `search_similar` and `start_investigation`, authenticated with personal API keys. | S–M |
| 4 | Runbook catalog matched and cited | HolmesGPT, FireHydrant, PagerDuty | A runbooks table, or markdown in the repo, tagged by service, alert and severity. The report cites the matched steps; offer "draft a runbook from this incident". | S–M |
| 5 | Kubernetes context | HolmesGPT, k8sgpt (Apache-2.0 analyzer list), Robusta | A read-only worker source for pods, events, restarts, OOMKills and rollout history. Rollouts join the change timeline next to CI/CD runs. | M |
| 6 | Alert deduplication, grouping and correlation | Keep (MIT core), PagerDuty, Robusta | A fingerprint on alert intake, plus time-window and label rules. A new alert attaches to an open incident instead of starting another investigation. | M |
| 7 | Change tracking beyond CI | RunLore, Robusta, Coroot | Webhooks from feature-flag tools (LaunchDarkly, Unleash, Flagsmith) and Argo CD/Flux into the same changes table, so the analyst sees flag flips and config pushes. | S–M |
| 8 | Slack bot (then Teams) | incident.io, Robusta, Cleric | Slash commands, a first-pass summary in the incident channel, and approval buttons in the thread using the existing owner-approval flow. | M |
| 9 | Timeline capture and catch-up summary | Rootly, incident.io, Dispatch | Store channel messages, alert changes, deploys and approvals in the incident timeline; a rolling summary feeds the postmortem. | S–M (after 8) |
| 10 | Evaluation harness | HolmesGPT (150+ scenarios) | Recorded incidents with expected causes, run against model profiles. A results table next to cost. The replay mode is the base. | M |
| 11 | Identifier masking before model calls | k8sgpt `--anonymize`, OpenSRE | Replace emails, IPs, hostnames and customer ids with placeholders before the model, and map them back after. Pairs with fixing M4. | S |
| 12 | MCP client for long-tail sources | HolmesGPT, OpenSRE, Aurora | Per-project allowlisted read-only MCP tools. Each call is logged as evidence, with a cost cap. | M |
| 13 | Trace analysis (OTLP traces, Tempo/Jaeger) | HolmesGPT, Coroot, SigNoz | Accept OTLP traces or query Tempo. Compare slow or erroring spans in the window against a baseline. | M |
| 14 | Postmortem templates and action items | Dispatch, incident.io, Aurora | Templates, action items with owners and due dates synced to Jira, and export to Confluence/Notion. | M |
| 15 | Service catalog and dependency graph | Backstage import, Coroot, Traversal, Keep topology | Services with owners, repos, runbooks and dependencies, seeded from Backstage `catalog-info.yaml` or service-graph metrics. Enables blast radius and topology-based correlation. | M–L |

Lower priority: on-call and escalation (L; Grafana OnCall OSS was archived in 2026, so integrate with PagerDuty or Opsgenie instead), status pages (M), SLOs and error budgets (M), eBPF (L; integrate Coroot), multi-agent parallel investigation (L; a cheap version is running per-source queries in parallel).

### Licensing

- **Code can be reused** (keep the notices; Apache-2.0 also needs NOTICE files and a statement of changes):
  - Apache-2.0: HolmesGPT, k8sgpt, Netflix Dispatch (archived), Coroot, mcp-grafana, OpenSRE, Aurora, RunLore.
  - MIT: Robusta, Keep outside `ee/`, SigNoz outside `ee/`.
- **Ideas only:**
  - AGPL-3.0: OpenObserve and Grafana OnCall OSS. Copying their code into a network-served app triggers AGPL obligations.
  - Proprietary: incident.io, Rootly, FireHydrant, PagerDuty, Datadog, Resolve.ai, Cleric, Traversal, Komodor.
- Check each LICENSE at the exact commit before copying anything.

## 4. Suggested order

1. **Security fixes:**
   - H1, the sandbox: per-run isolation;
   - M1, the open redirect;
   - M2, the sign-in lockout;
   - M3, the GitHub Enterprise token redirect;
   - M4, redaction;
   - M7, the temporary password.

   Each is small to medium. Fix M1, M3, M4 and M7 first, because they're cheap.
2. **Reliability fixes:**
   - M5, M6 and M11: approvals;
   - M8: discovery lease;
   - M9: time budget;
   - M10: IPv6 ordering.
3. **Adopt features 1–4** (similar incidents, calibrated confidence, MCP server, runbooks): high value and small to medium effort. Then Kubernetes, alert grouping and change tracking.
4. **Update `scripts/security-probe.py`:** fix the outdated `INT-kind` check, and fold in the Phase 6–8 probe and the M1, M2 and M7 reproductions, so they stay fixed.
