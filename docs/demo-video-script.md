# Demo video script (about 3 minutes)

Record against a demo-profile installation. Every screen shows DEMO DATA labels; keep them in frame. Start the investigation in step 3 before you begin recording, or cut the wait: the test-runner stage takes a few minutes on the first run.

Do not show `.env`, the Integrations page with a real credential, or a terminal with environment variables.

| Time | Screen | Narration |
|---|---|---|
| 0:00 | Login page | "When production breaks, someone has to find out why. HauntOps is an open-source investigator you host yourself. It never touches production." |
| 0:10 | Architecture table in the README | "It's a Frankenstein: a Next.js UI, an ASP.NET Core API, a Python LangGraph worker and a locked-down test sandbox, stitched together by JSON Schema contracts and one PostgreSQL database. One `docker compose up`." |
| 0:25 | Click **Explore the demo**, then the Overview | "Everything you're about to see is demo data, and it's labelled that way everywhere." |
| 0:35 | Create incident: Sample e-commerce, "Checkout fails with HTTP 500", start 2026-01-15 10:05 UTC | "An on-call engineer types what they know." |
| 0:45 | Click **Investigate**; **Live investigation** tab | "Each stage writes to the database first, then appears here live. Triage, logs, metrics, deployments, code, tests, analysis, report. In replay mode with no recording, triage says it couldn't use a model instead of making something up." |
| 1:05 | **Evidence** tab | "Fifty-four errors grouped from the logs. A secret in a log line, redacted. A log line that tries to give the AI instructions, kept as data. The stack frame mapped to the exact method, and the recent commit that changed it. A correlation, and it says so." |
| 1:30 | Scroll to the test-run evidence | "Then it ran the repository's own tests, in a sandbox with no network: they fail at that commit and pass at its parent. That's a reproduction, not a guess." |
| 1:45 | **Root cause analysis** tab | "Competing hypotheses, ranked by an investigative score: supporting minus contradicting evidence. It's not a probability, and it says so. A critic challenges each one." |
| 2:05 | **Report** tab, click **Download Markdown** | "The report is assembled only from stored evidence. Every fact cites it." |
| 2:15 | **Proposed actions**: propose a Slack message, expand "Exactly what will be sent", approve | "No Jira issue or Slack finding is posted without a person approving the exact text. Slack isn't connected here, so it records 'not executed' instead of pretending." |
| 2:30 | Project page, audit trail | "And every step is in an append-only audit trail." |
| 2:40 | `.kiro/` folder in Kiro: steering, specs, agents, hooks | "We built it in Kiro: steering for the rules, eight specs, a 25-task plan with one commit per task, development agents, and hooks that check every write for secrets and unlabelled demo data." |
| 2:55 | Login page or logo | "HauntOps. When production breaks, AI hunts down the ghost." |

## Before recording

- [ ] `docker compose up -d --build --wait` on a demo-profile `.env`; every service healthy.
- [ ] Run one investigation beforehand so sandbox packages are warm.
- [ ] Browser window at 1280×800 or larger, zoom 100 %, no other tabs or bookmarks visible.
- [ ] If live mode with a real key is used for a take, say so on screen; the default replay mode makes no model calls.
