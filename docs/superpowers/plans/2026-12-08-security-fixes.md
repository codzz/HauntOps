# Security fixes from the 2026-12-08 deep analysis

> Executed inline with TDD (superpowers:executing-plans). Source: `docs/verification/2026-12-08-deep-analysis.md`.

**Goal:** fix the High finding and the five security Medium findings (H1, M1, M2, M3, M4, M7), each proven by a test that fails first.

## Tasks

1. **M1, open redirect after sign-in.**
   - Change: the web login page and `OidcSignIn.SafePath` keep a return path only if it parses as a same-origin URL with no control characters.
   - Tests: the API covers `SafePath` (tab, newline, `/\t/host`, `//host`, `/\\host`, `https://host`). A browser test: `/login?next=%2F%09%2Fevil.example` lands on the overview.
2. **M7, temporary password enforced by the API.**
   - Change: the session cookie carries a `must-change-password` claim. While it is set, a middleware answers 403 to every API route except `GET /auth/me`, `POST /auth/password`, `/auth/logout` and `/auth/logout-everywhere`, and no API key can be created.
   - Tests: a flagged user gets 403 on projects and API keys, and 200 after changing the password.
3. **M3, GitHub Enterprise token stays on its host.**
   - Change: `apiBase` must be on the repository's host, and a changed `apiBase` (or a Jira `siteUrl`/`email`) needs the credential re-entered.
   - Tests: a foreign host gives 400; same host with no secret, when the address changed, gives 400 on `secret`.
4. **M4, redaction.**
   - Change: `safety.py` catches prefixed and JSON-quoted keys and common token formats: Basic auth, Slack, OpenAI and Anthropic `sk-`, GitHub `github_pat_`/`gh*_`, GitLab `glpat-`, Google `AIza`, Slack webhooks, Azure `AccountKey=`/`SharedAccessSignature=`.
   - Tests: a table of inputs that must be redacted, and plain text that must be left alone.
5. **M2, sign-in limit per real client address.**
   - Change: `ForwardedHeaders` reads `X-Forwarded-For` (one hop, the rightmost value), trusted only from loopback and private networks, which is where the web container sits. "Forgot password" gets its own bucket.
   - Tests: exhausting the limit as one forwarded client leaves another forwarded client's sign-in working; forgot-password traffic does not use the sign-in budget.
6. **H1, sandbox isolation.**
   - Change: each run gets its own `TMPDIR` inside the run folder. When no run is active (after a run ends and before a run starts), the server kills every process of its uid except itself and empties `/tmp` and leftover `/work` entries.
   - Tests: a test that forks a detached child writing a heartbeat file is dead after the run; a file left in `/tmp` is gone before the next run.
   - Docs: correct `docs/sandbox.md`.

## Rulings

- **M2:** `X-Forwarded-For` is trusted only from private and loopback peers, using the rightmost value. Next.js forwards the header unchanged, so behind Caddy (or any proxy that sets it) each client gets its own budget. Without such a proxy the web port is bound to localhost, so only local users could spoof it. Cost if wrong: a deployment with an outer proxy that does not set the header shares one bucket, which is today's behaviour.
- **H1:** a cleanup sweep, not a uid per run. The container has no capability to switch users. With `SANDBOX_MAX_CONCURRENT > 1`, the sweep waits until the pool is idle. Cost if wrong: with concurrent runs enabled, a process escaped from one run can live while other runs are active (already documented as the concurrency trade-off).
