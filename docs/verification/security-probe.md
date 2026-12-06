# Security probe, 2026-12-06

A black-box test of a throwaway HauntOps stack in the standard profile, built from this working tree. It used five accounts (an administrator, two project owners, a member and a victim account for lockout), two projects and every credential type. Repeat it with:

```powershell
powershell -ExecutionPolicy Bypass -File scripts/security-probe.ps1
```

The script starts its own stack on ports 23000, 28080 and 25432 under the Compose project `hauntops-probe` and removes it afterwards. It never touches your installation.

## Result

158 checks, all passing after the two fixes below. Before the fixes, 13 checks failed.

| Area | Checks | What was tried |
|---|---|---|
| First-run setup | 6 | wrong token, weak password, a second setup after the first, demo sign-in on the standard profile |
| Authentication | 19 | anonymous reads and writes, forged cookie, non-admin access to admin endpoints and user creation, account enumeration, lockout after repeated failures, cookie flags, sessions ending after a password change and after logout |
| Cross-project isolation (IDOR) | 46 | another user reading 20 project-scoped endpoints, 21 writes (status change, investigate, approve, add self as owner, rotate secrets, save integrations, ingest logs, create incidents in the project), and 5 lists that must not leak the project |
| Member limits | 14 | a member trying 11 owner-only actions, removing the owner, the last owner leaving, mass assignment of `origin` on project creation |
| CSRF and headers | 9 | cross-site and same-site state changes with a session, form-encoded bodies, API and web security headers, CORS for another origin |
| Stored XSS | 3 | script text in incident fields returned as JSON, the Markdown report served as a download, the server-rendered page |
| Injection | 10 | SQL-like search text, sort field injection, oversized and negative paging |
| SSRF and validation | 13 | `file:` and `javascript:` repository URLs, a metadata IP and a path trick as the Jira site, a fake Slack host, unknown integration kinds, field lengths, bodies over 1 MiB, invalid status changes |
| Tokens and webhooks | 17 | a log token writing to another project, reading data or acting as a session; future timestamps and unknown levels; wrong secret, stale timestamp, unknown project and bad signature on the signed webhook; replays; one project's secret used for another |
| Alert receivers | 9 | both senders, replays, no token, a log token, another project's token, an unknown project, a body over 256 KB |
| Approvals and audit | 6 | the "not executed" outcome without an integration, deciding twice, rejecting without a note, unknown action types, audit entries present and free of credential values |
| NUL characters | 14 | U+0000 in search, incident, project, service, token, member, note, approval, log, login, webhook and receiver fields |
| Rate limits | 1 | 40 receiver requests in a row from one address |

## Fixed

### NUL characters caused server errors (medium)

A NUL character (U+0000) in almost any text field returned 500. PostgreSQL cannot store NUL in text, so the database rejected the value after validation had passed. 12 inputs were affected, including the unauthenticated sign-in form and the signed webhook. Nothing was stored and nothing leaked, but any user, collector or alert sender could fill the server log with errors.

Fix: `services/api/HauntOps.Api/Security/RequestInputGuard.cs` refuses, with 400 "Text must not contain NUL (U+0000) characters.", any request whose query string holds a NUL or whose JSON body holds the escape `\u0000`. An escaped backslash before it (`\\u0000`) is ordinary text and passes. Tests: `InputSafetyTests`.

### Oversized bodies on webhooks returned 500 (low)

A body over 256 KB sent to the signed webhook or the new receivers returned 500 instead of 413, because those handlers read the raw body themselves. `docs/security.md` already promised 413.

Fix: the same guard answers 413 when the declared length is over the endpoint's limit, and the exception handler maps a body that turns out too large while being read to its own status code (413) instead of 500. Tests: `InputSafetyTests`.

## Open

- **Live updates after leaving a project (low).** A member who is removed from a project keeps receiving that project's live investigation events on a browser connection that is already open, until it reconnects. Every API read checks membership, so they cannot load anything new, but the event summaries keep arriving. A fix would remove the user's connections from the project's investigation groups when their membership ends.
- **Integrations are tested against fake providers only.** GitHub, Jira and Slack calls are covered by tests with fake HTTP handlers. None has been run against a real account.
- **Browser tests are timing-sensitive under load.** In the full run, 6 of 78 tests timed out while two stacks shared the machine. All 6 passed when rerun on a quiet stack. One smoke test also failed once on a freshly started stack and passed twice in a row afterwards.
