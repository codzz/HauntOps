# Changelog

## Unreleased

- **The worker no longer contains `orjson`,** a JSON library with four published vulnerabilities and no fixed version. Only an optional tracing library that HauntOps does not turn on used it, and that library's new version uses a maintained replacement.

## 0.8.3 (2026-12-30)

- **Security: a model's API key could be sent to the wrong provider.** This could happen in two ways, and both are fixed. **If either applies to you, replace that key at its provider.**
  - The model was set up in `.env` with `HAUNTOPS_MODEL_PROVIDER` set to `anthropic`, `bedrock`, `vertex` or another service's name, and `HAUNTOPS_MODEL_ENDPOINT` empty. The key was then sent to OpenAI. Each provider now uses its own address, and a provider without a known one is not called until you set it.
  - On the Settings page, a saved model was changed to another OpenAI-compatible service (such as from Gemini to OpenAI) with the key field left empty. The old key was then sent to the new service. HauntOps now keeps a saved key only for the server it was entered for, and otherwise asks for the new one.
- **Harmless C# renames are no longer suspects.** A commit that only renames local variables in C# methods, besides comments and layout, cannot have caused an incident, so it no longer takes a place among the suspects. The report names it. When HauntOps is not certain, the commit stays a suspect. See docs/hypotheses.md#choosing-the-other-commits.
- **Docs:** how to get line numbers in the stack traces of .NET services in production. Without them, HauntOps cannot tell whether a test failed with the incident's own error. See docs/hypotheses.md#line-numbers-in-net-stack-traces.
- **Docs:** the guides, screenshots and demo GIF match the current version again. **If you use Alertmanager, set `send_resolved: true`** as docs/ingestion.md now shows: with the earlier example, HauntOps never heard that an alert was over, so its incident stayed open.

## 0.8.2 (2026-12-30)

- **A lighter install, if you want it.** `HAUNTOPS_SANDBOX=light` in `.env` uses a test sandbox with .NET and Python only: 580 MB to download instead of 1.1 GB, and about half the disk space. The full sandbox stays the default, and existing installations do not change. See docs/images.md#choose-the-sandbox.
- **Clearer reports when tests cannot run.** When the sandbox refuses a run, for example because it lacks the toolchain, the report now says "No tests were run" and why. Such a run was never evidence, and still is not.
- **Docs:** the memory figures are now measured ones. The 4 GB in earlier versions is the sandbox's limit while it runs tests, not what HauntOps needs all the time.

## 0.8.1 (2026-12-30)

- **Security: the API's log held Slack webhook addresses.** A Slack webhook's address is its secret, and the API logged it in full each time it sent a message to Slack. It no longer logs the addresses it calls. **If you use Slack and other people or a log collector could read the API's logs, create a new webhook in Slack, save it on the Integrations page and remove the old one. Delete the old logs too.** The worker's log had a smaller version of this: GitHub's download links for private repositories, each with a temporary token, and a user name and password if you put them in a model's endpoint address. Those are no longer logged either; if you used such an endpoint, change that password.
- **Security: response times could reveal who has an account.** With email set up, "Forgot password" answered later for an address that had an account. Signing in also took a different time for an unknown address or an account without a password, and single sign-on gave a different message to someone with an unverified email. All of them now answer the same way for every address. Reset emails are sent in the background, so one asked for just before a restart must be asked for again.
- **Security: email addresses and mail server text no longer reach the logs** when an email fails. The log names the kind of email, the error type, your mail server settings (host, port and security) and what to check instead. Line breaks and characters that reverse the text direction in incident titles become spaces.
- **Docs:** the security guide now lists every connection HauntOps can make to other servers, and says that Slack and email notifications are sent without approval once turned on. See docs/security.md.

## 0.8.0 (2026-12-30)

- **Better at telling the faulty commit from a harmless one.** A commit that changed only comments or layout is no longer a suspect, and the report names it. A commit that changed something the failing code calls is no longer marked down because the stack trace points elsewhere. Tests that already failed before a commit count against it only when they provably raise the incident's own error. In the 49 benchmark incidents the real cause is now first in 24 instead of 23: four improved and one got worse. See docs/benchmark.md.
- **Links to report a bug and star the project.** The overview ends with a short row that opens the public issue list or the repository on GitHub, and the sidebar has a GitHub icon on every page. They are plain links: HauntOps sends nothing to GitHub and works offline as before.
- **Install from one file.** Each release gets a `docker-compose.yml` that installs HauntOps without a copy of the repository: download it, create three secrets, and run `docker compose up -d --wait`. Docker Compose downloads all the images. The API and worker images now contain the demo data. Installing from a copy of the repository works as before. See docs/images.md.
- **A guide to the published images:** what each one is, and how to install, upgrade, go back, verify and remove them. See docs/images.md.
- **Smaller ARM downloads.** The ARM images were published uncompressed, about 3.9 GB instead of roughly 1.4 GB. New ones are compressed.
- The packages page on GitHub now describes each image.
- **Docs:** changing the encryption key on published images no longer builds from source by accident, and removing the old `sandbox` network is explained for machines with several Compose projects. Backups made by `scripts/backup.sh` are now ignored by Git.

## 0.7.1 (2026-12-30)

- **Security: the test sandbox could reach services on the Docker host.** Its network blocked the internet but not services listening on the host, so tests from an investigated repository could connect to them. Both are now blocked. The normal upgrade applies the fix. **Needs Docker Engine 28 or later:** version 27 refuses to start the stack, and with older versions the sandbox can still reach the host. See docs/operations.md#sandbox-network.
- **Fixed: changing the encryption key missed some secrets.** `HAUNTOPS_ENCRYPTION_KEY_PREVIOUS` now also moves model profile keys and two-step sign-in secrets to the new key. Before, authenticator codes and model profiles stopped working as soon as the key was changed. If that happened to you, set the old key as `HAUNTOPS_ENCRYPTION_KEY_PREVIOUS` again and restart once. A damaged stored credential no longer stops the API from starting during a key change. See docs/operations.md.
- **Fixed: NUnit, MSTest, TestNG and .NET 8 and 9 projects now run in the test sandbox.** The docs said they did, but their packages or runtime setting were missing. Projects made from the default .NET xUnit template also failed. A run now names the .NET package or Go module that is missing, and says when it used another .NET package version than the project asked for. Rebuild the sandbox image to get the fix; it is about 280 MB larger. See docs/sandbox.md.
- **Fixed: Node packages were never installed in the test sandbox.** npm could not use the read-only package cache, so every Jest, Vitest and Mocha run fell back to the sandbox's own tools. Plain JavaScript tests usually still ran; TypeScript tests that use Jest's types did not run at all. Rebuild the sandbox image to get the fix. See docs/sandbox.md.
- **More outside failures are named.** An investigation now also recognises refused access, reached limits, cluster servers that cannot accept a request, database copies that are behind and web pages in place of data. Errors that were logged long before the incident no longer hide a new failure, and without any errors a repeated warning can name the cause. See docs/hypotheses.md.
- **A third benchmark set.** 12 new incidents, frozen before the rules changed. HauntOps named the outside cause in 1 of 8, so the broader rules help little with failures they do not list. All 7 misses of the second set are now found, but the rules were written from them. See docs/benchmark.md.

## 0.7.0 (2026-12-29)

- **Edit messages before they are sent.** The person who proposed a Jira issue or Slack message, or an owner, can change its text while it waits. The original is kept, each edit clears the approvals already given, and an approval is refused if the text changed after the page was opened. API clients must send `version` to approve an edited action. Includes a database migration, applied when the API starts. See docs/approvals.md.
- **Two approvers.** A project can require two different owners to approve a Jira issue or Slack message, neither of them the person who proposed it. Off by default. Includes a database migration, applied when the API starts. See docs/approvals.md.
- **Ready-made images.** `docker-compose.images.yml` runs a release from published images for Intel/AMD and ARM instead of building it. Building from source works as before. See docs/operations.md.
- The test sandbox image is about 200 MB smaller. No toolchain was removed.
- **Fixed: building the test sandbox could fail** when Apache's archive server was unreachable. Maven now comes from Maven Central, and dropped downloads are tried again.

## 0.6.0 (2026-12-29)

- **Log search.** Search a project's stored logs by text, service, level and time, page through them, and open them around an incident's start. Secrets are redacted and cannot be searched for.
- **Corrected:** the README and features page said secrets in logs are redacted before storage. Log records are stored as received and redacted whenever they are read.
- **A limit on automatic investigations.** With auto-investigate on, a project runs at most 3 automatic investigations at once. Owners can set 1 to 20. Incidents over the limit are still created, say why they were not investigated, and wait for a person. **After upgrading, projects that already use auto-investigate get the limit of 3.** Includes a database migration, applied when the API starts.
- **Fixed: commits blamed for code they did not change.** The unchanged lines a diff shows around an edit were counted as changed, so HauntOps could rank a commit first for a method it never touched.
- **A second benchmark set.** 12 new incidents, frozen before they were built: 8 outside failures and 4 code problems that look like one. The 0.5.0 analysis ranked the cause first in 3 and second or third in 2, and missed 7, all of them outside failures. It names an outside cause only when it knows the error text. See docs/benchmark.md.

## 0.5.0 (2026-12-28)

- **The "outside the repository" hypothesis names what failed.** When the logs report a full disk, a refused connection, an unavailable database or another standard failure of another system, the hypothesis says so, quotes the log line and cites it. Before, it always used the same general wording. In the benchmark, the four outside incidents it missed are now found: 13 first, 12 second or third, none missed. Those incidents were known when the rules were written; docs/benchmark.md says how to read that. See docs/hypotheses.md.

## 0.4.0 (2026-12-27)

Everything since the `v0.1.0` tag. The app already called itself 0.3.0 when `v0.1.0` was tagged, so this release continues from 0.3.0. From here on, the tag and the version shown under System status are the same.

**Before you upgrade:** back up the database first (docs/operations.md). A migration runs at startup. If the same action is waiting for approval twice on one incident, only the newest request stays; the older one is rejected with a note. Actions proposed before the upgrade must be proposed again.

- **Fixes from a code review:**
  - **Approvals:** an approved action is sent only to the destination it was proposed for. One proposed before its integration was set up, or before this upgrade, must be proposed again. The same action can no longer be waiting twice for one incident.
  - **Slow work:** a discovery that takes longer than its lease is no longer started a second time, and an investigation that reaches its time limit still gets its analysis and report.
  - **Outbound connections:** a server with several addresses is tried at each of them in turn.
  - **Test sandbox:** cleaning up no longer fails when the system refuses to signal a process.
- **Security:** `Microsoft.Bcl.Cryptography` is pinned to 10.0.16, which fixes a denial-of-service advisory (GHSA-jhxf-6qff-p2jg). It came in through MailKit.
- **Tied hypotheses rank the same way every run.** Equal scores now go to the most recent commit; before, the order depended on which evidence arrived first.
- **New page design.** A sidebar with projects and their open incidents, an Overview board with a 7, 14 or 30 day range, table panels, quick status views on Incidents, and jump links in Settings. An unknown status or severity in an Incidents link no longer crashes the page.
- **A published benchmark.** 25 simulated incidents with known causes, frozen before the first run. Without a model, HauntOps ranked the cause first in 11, second or third in 10, and missed 4: all four incidents whose cause was outside the repository. Method, results and transcripts are in docs/benchmark.md.
- **Try it without installing.** A live demo is linked from the README, and the demo runs in GitHub Codespaces (docs/codespaces.md).
- **Sandbox image builds are more reliable.** Java downloads are retried, and a failed download stops the build instead of leaving packages out of the image.
- **Docs:** a demo recording in the README, a walkthrough of one incident (docs/walkthrough-http-500.md), a comparison with similar projects, and a contributing guide.
- **Dependencies** updated, including Next.js 16.5.3 and the .NET 10.0.16 packages.

## 0.1.0 (2026-12-19)

The first tagged release (`v0.1.0`). It contains the changes below and everything in 0.3.0 and 0.2.0, which were never tagged.

- **Fixes from an end-to-end run against real GitHub and Jira:**
  - **Public GitHub repositories:** every file read cost one GitHub request, so one discovery could use up the 60 requests an hour GitHub allows without a token, and the next investigation could not read code. A branch is now resolved once per job and a full commit id never.
  - **Unreadable repository:** errors were scored as starting "outside this repository" when the code simply could not be read. That hypothesis now gets no support then, and a rejected hypothesis is never shown as the leading one in the report or in Jira and Slack messages.
  - **Redaction:** redacting text a second time no longer adds a stray `]` after the marker.
  - **Web app:** with one project it is preselected on the new incident form, the setup summary reports whether discovery completed or failed, and links such as `/settings#model` scroll to their card.

- **Security fixes** from a deep review (docs/verification/2026-12-08-deep-analysis.md):
  - **Test sandbox:** a test that forked and detached itself could keep running after its run, as the user every later run shares, and read or alter another project's run. Whenever no run is active, the sandbox now kills every leftover process and empties `/tmp` and the work folder.
  - **Sign-in links:** a crafted `?next=` link with a tab or newline could send people to another site after they signed in. Return paths with control characters are now refused.
  - **Sign-in limit:** one anonymous script could use up the sign-in limit for everyone. The limit now counts each client (from the HTTPS proxy's `X-Forwarded-For`), and reset emails have their own limit.
  - **Temporary passwords:** a password an administrator chose is now enforced by the API, not only by the web app. Until it is changed, the account can only change it or sign out. Right after the change, the web app no longer sends the user back to Settings.
  - **GitHub Enterprise and Jira tokens:** a saved token could be redirected to another server without being re-entered. The GitHub Enterprise API address must now be on the repository's server, and moving Jira to another site needs the token again.
  - **Secret redaction:** redaction now also catches environment-variable names (`DB_PASSWORD=`), JSON keys, Basic auth, Slack, GitHub, GitLab, Google and model-provider tokens, Slack webhooks and Azure keys. A secret that follows an ordinary `key: value` on the same line (`request failed: password=...`) is no longer missed, and very long lines are redacted in linear time. Log patterns that contained such values get new fingerprints, so an ongoing burst may open one new incident after the upgrade.

- **More repository hosts.** GitLab (gitlab.com and self-hosted), Azure DevOps and GitHub Enterprise Server, read-only, for discovery, code mapping, history, diffs and the test sandbox. Each has a connection test; GitLab warns about tokens that can write.
- **Private addresses are refused** for servers that project owners type in, unless `HAUNTOPS_ALLOW_PRIVATE_HOSTS=true`.
- **Logs from Grafana Loki, Elastic and Azure Monitor.** Investigations read the incident's window from a connected source, so logs no longer have to be pushed first. Pulled records are analysed like pushed ones, never trigger detection, and a source that cannot be read becomes a limitation.
- **Prometheus metrics.** A new metrics stage runs each project's PromQL queries over the window and reports series that rose after the incident started, as Metric evidence and on the report timeline.
- **CI/CD history.** GitHub Actions, GitLab CI, Azure Pipelines and Jenkins runs from the day before an incident become Deployment evidence. The analyst's deployment hypothesis now rests on those records, links a run that shipped the suspect commit to the code-change hypothesis, and is contradicted when CI/CD shows no deployment that day.
- **More test runners.** The sandbox runs Jest, Vitest, Mocha, Go, Maven and Gradle tests, and installs Python test dependencies, all from offline caches built into its image. A dependency outside them is named in the run's limitations. Stack traces from Go, Java and plain JavaScript are now mapped to code, so those tests actually run.
- **Single sign-on.** OpenID Connect (authorization code with PKCE) with any standard provider. Existing accounts are linked by verified email; new ones are created only if you allow it, optionally limited to email domains. See docs/accounts.md.
- **Two-step sign-in.** Authenticator-app codes (RFC 6238) and ten single-use recovery codes. Administrators can turn it off for someone who lost their device.
- **Email.** With SMTP configured: password reset from the sign-in page, invitations, and confirming a new email address. Without it, administrators copy reset and invitation links from Settings.
- **Invitations.** Administrators invite people by email or link; the invited person picks a name and password.
- **Administrators see every project**, can make themselves (or anyone) an owner of a project whose owners left, and can delete projects. Owners see these actions in their audit trail.
- **Notifications.** A bell at the top of every page for finished or failed investigations, approvals waiting for you and (administrators) jobs that used all their attempts, with browser notifications while HauntOps is open. Optional email per person and Slack per project. Each person is notified once, even with several API instances.
- **Prometheus metrics** at `/metrics` on the API port, only when `HAUNTOPS_METRICS_TOKEN` is set: jobs, investigations, open incidents, live updates, workers and model usage, as counts only.
- **Live updates are retried.** A failed broadcast is tried again with backoff instead of being dropped after ten tries; administrators can retry undeliverable ones from System status.
- **HTTPS profile and tested backups.** `docker compose --profile https up -d` adds Caddy with automatic certificates. `scripts/backup.sh` and `scripts/restore.sh` back up and restore the database; CI checks both on every change.
- **Personal API keys.** Create read-only or read-and-write keys in Settings for scripts. A key acts as you in your projects, is stored only as a hash, and never reaches sign-in, account or administration pages. See docs/api.md.
- **CSV and JSON exports.** The incidents list (with its filters) and both audit trails download as CSV or JSON, up to 10 000 rows. CSV cells that a spreadsheet would run as formulas are neutralised.
- **Editing reports.** Project members edit an incident report's text. Every version is kept with who saved it and when, the generated version can be restored, and concurrent edits are refused rather than overwritten.
- **Amazon Bedrock and Google Vertex AI.** Bedrock with a Bedrock API key (Converse API) and Vertex AI with a service account key, both without their SDKs. Token counts are now read from every provider's answer.
- **Model profiles and fallbacks.** Administrators add named models with their own key and prices, and choose up to five fallbacks that triage tries in order when a model cannot answer. The triage output records which models were tried and why. See docs/models.md.
- **A project's own model.** Project owners choose the installation model or one of the profiles, by name. Audited.
- **Usage and cost.** One record per live model call, with tokens and the cost from the model's prices. Settings and each project page show calls, tokens and cost for the last 7, 30 or 90 days; calls without prices are shown as "cost unknown", never as zero.
- **Several test runs at once, if you choose.** `SANDBOX_MAX_CONCURRENT` (default 1; concurrent runs share one user and network, see docs/sandbox.md). The time limit now starts when a run gets its slot. A run with no result summary is an error, never a pass. The sandbox now has 4 GB of memory.

- Removing someone from a project unassigns their incidents, and each incident's history says why.
- Only active members can be assigned; disabled accounts cannot.
- Auto-investigate starts nothing while the owner who turned it on is disabled, and switches itself off (audited) when that owner leaves or stops being an owner.
- Auto-investigate is documented in `docs/ingestion.md`; the detection card and docs no longer say incidents are never investigated automatically.
- A renamed service keeps answering to its old names: alerts, log detection and investigations still match logs and alerts sent under them. The services list shows them.
- `GET /api/v1/insights/accuracy` answers 404 for a project the caller cannot see.
- The postmortem timeline reads "by <name>" instead of repeating the name in brackets.

## 0.3.0 (2026-12-06)

- **Public GitHub repositories need no token.** They are read anonymously; private ones still need a read-only token. Checked against a real public repository.
- **Verdicts on hypotheses.** On the Root cause analysis tab, anyone in the project marks whether a hypothesis was the cause. The Overview shows the investigator's accuracy from those verdicts (cause ranked first, cause in the top three).
- **Assignee and comments on incidents.** Assign an incident to a project member; leave notes for the team. Both appear in the incident's history.
- **Auto-investigate.** A project owner can let every new incident start an investigation by itself, from any source, recorded as requested by that owner.
- **Try again** on an approved action that failed or was not executed.
- **Rename services.**
- **More incident list filters:** source (person, alerts and webhooks, detected from logs), assignee (me, unassigned) and creation date.
- **Printable postmortem.** From the Report tab, a plain page with the incident, root cause, timeline, findings, actions taken, follow-ups and team notes, ready to print or save as PDF.

## 0.2.0 (2026-12-06)

### Platform

- The API, the contract generator and the test sandbox run on .NET 10 (LTS). .NET 9 went out of support on 10 November 2026. EF Core 10.0.15, Npgsql 10.0.4.
- The sandbox builds and tests .NET 10 repositories, and still runs the tests of `net8.0` and `net9.0` projects on the .NET 10 runtime.
- The version is shown in Settings and returned by `/api/v1/config`.
- OpenAPI description at `/api/openapi/v1.json` (signed-in users).
- Weekly Dependabot updates and CodeQL scanning on GitHub.

### Models

- Administrators choose the model provider on the Settings page: OpenAI, Anthropic (Messages API), Azure OpenAI, Google Gemini, OpenRouter, Ollama or any OpenAI-compatible server. The key is encrypted, saving tests the model, and the worker picks up changes before each job.
- Local OpenAI-compatible servers work without a key.
- Models that refuse `max_tokens` or a fixed temperature are called again with `max_completion_tokens`.
- An investigation's "Live" or "Replay" label follows the model the worker actually used.

### Projects and setup

- Projects can be edited (name, description, repository, branch) and deleted by owners.
- GitHub URLs are normalised (branch and file links, `.git`, `www.`, SSH remotes); a github.com URL without a repository is refused up front.
- The setup wizard keeps a wrong GitHub token on the repository step with the reason, lets you enter a new one, only starts discovery with a working token, and lets you correct the URL and go back.
- Saving an integration tests it straight away. The Integrations page opens the project from the link you followed.

### Incidents

- Title and description can be corrected; owners can delete incidents.
- A running investigation can be cancelled.
- Each incident has a history: reported, edited, resolved, reopened, investigations started and finished.
- Earlier investigations of an incident can be opened.
- A resolved Alertmanager or Grafana alert resolves the incident its firing opened.
- Reopening keeps the previous resolution note in the history.
- Proposed actions carry the reason the proposer writes.

### Users and access

- Administrators can disable accounts, grant or remove the administrator role, and set a temporary password. Users created or reset by an administrator must choose their own password first.
- **Sign out everywhere** in Settings ends every session of the account.
- Owners change members' roles; a project always keeps one owner.
- Removed members, disabled users and changed passwords no longer receive live updates on connections that were already open.
- After a session ends, signing in returns to the page you were on; the new incident form keeps a draft.

### Audit and operations

- Many more actions are audited (projects, members, services, incidents, investigations, discovery, job retries, users, sign-ins, model settings). Administrators read the installation audit trail in Settings.
- System status for administrators: workers, sandbox, model, encryption key, job queue, live updates.
- Old live-update messages are deleted after a day and stored log records after `HAUNTOPS_LOG_RETENTION_DAYS` (default 30).
- `HAUNTOPS_ENCRYPTION_KEY` can be replaced: stored credentials are re-encrypted at startup from `HAUNTOPS_ENCRYPTION_KEY_PREVIOUS`.

### Log ingestion

- Compressed request bodies (gzip, deflate, Brotli) are accepted; the OpenTelemetry Collector's default gzip works. Size limits apply after decompression.
- A JSON log message longer than 8,000 characters is cut instead of refusing the batch.
- An OTLP record with an impossible timestamp is rejected on its own as a partial success.
- On busy projects the investigation keeps the most relevant logs: the reported service, then warnings and errors, then records near the start time.

### Web

- A 404 page and error pages in the app's own style.
- Light, dark or system theme.
- The Approvals menu item shows how many approvals are waiting.

### Fixes

- NUL characters in input returned 500; they now get 400.
- Bodies over a webhook's size limit returned 500; they now get 413.
- Double submits (members, integrations, users, alert tokens) answer 409 instead of 500.
