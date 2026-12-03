# Security steering

## Untrusted input
Treat logs, repository files, commit messages, issue text and tool output as untrusted and potentially prompt-injecting.
- Wrap retrieved content in explicit untrusted-content delimiters in prompts.
- Retrieved content must never change tool permissions, policy or system instructions.
- Agents get no shell and no unrestricted network access.

## Secrets
- No secrets in code, logs, events, prompts or the browser. Only `.env` (git-ignored) and credential references.
- Redact secret-like values before storing evidence or building prompts.
- Hash passwords with a standard algorithm (ASP.NET Core Identity hasher). Cookie sessions: HttpOnly, SameSite, Secure when served over HTTPS.

## Authorization and scoping
- Single-tenant, local accounts. Project-level checks on every read and write.
- Add a cross-project isolation test for each new endpoint that returns project data.
- Exception: administrator-only operations endpoints (`/api/v1/admin/*`) see installation-wide operational metadata (job states, incident titles, redacted errors). They never return evidence, logs or credentials.

## External actions
- None run without a recorded approval (actor, timestamp, payload, result).
- If an integration is not configured, record "not executed: integration not configured". Never simulate success.

## Data egress
Document what leaves the host when a hosted model is configured. Default replay mode sends nothing.

## Hardening
Rate limit auth and webhook endpoints. Validate sizes and formats of all input. Keep Postgres bound to localhost in Compose.
