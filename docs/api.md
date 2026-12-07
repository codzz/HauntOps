# API keys, exports and report editing

Scripts reach the same API as the web app (`/api/v1/...`, through the web address or the API port) with a personal API key. Incidents and audit trails download as CSV or JSON. Project members can edit an incident report's text, and every version is kept.

## Personal API keys

Create a key under **Settings → API keys**. It is shown once. HauntOps stores only its SHA-256 hash and shows the first eight characters after `hok_` so you can recognise it later.

```bash
export HAUNTOPS_KEY=hok_...
curl -H "Authorization: Bearer $HAUNTOPS_KEY" "http://127.0.0.1:3000/api/v1/incidents?status=Open&take=20"
```

- **The key acts as you.** It sees and changes only what you can see and change, in the projects you belong to.
- **Access:**
  - **Read only** keys use `GET` and `HEAD`. Any other method answers 403.
  - **Read and write** keys can also create incidents, start investigations and change settings, as you.
- **Where a key cannot go:** sign-in and account pages (`/api/v1/auth/*`, except `GET /api/v1/auth/me` to see whose key it is), `/api/v1/account/*` (keys cannot create or list keys), user management (`/api/v1/users/*`), administration (`/api/v1/admin/*` and every other administrator action), first-run setup and the live-update connection (`/api/hubs/*`). Those answer 403. Even an administrator's key cannot reach them.
- **Expiry:** 30 days, 90 days, a year or never. You can have up to 20 active keys.
- **When a key stops working:** revoking it, expiry, or its owner being disabled or deleted stops it on the next request. Everything that ends all of your sessions also revokes all of your keys: changing or resetting your password (also by an administrator), **Sign out everywhere**, and turning on two-step sign-in. A key made with a stolen session therefore does not outlive the clean-up. Create new keys afterwards.
- **Audit:** creating and revoking a key are recorded in the installation audit trail. When a key was last used is shown next to it, updated at most once a minute.

A key in the `Authorization` header takes precedence over the session cookie. Other bearer tokens, such as project ingestion tokens and alert tokens, are unaffected: they are checked by their own endpoints.

## Exports

| Download | Who | Address |
|---|---|---|
| Incidents | Anyone, for the incidents they can see | `GET /api/v1/incidents/export?format=csv` (or `json`) with the incidents list's filters: `projectId`, `serviceId`, `status`, `severity`, `q`, `source`, `assignee`, `createdFrom`, `createdTo` |
| A project's audit trail | Project owners | `GET /api/v1/projects/{id}/audit/export?format=csv&from=&to=` |
| The installation audit trail | Administrators (signed in; not with a key) | `GET /api/v1/admin/audit/export?format=csv&from=&to=` |

The incidents list and both audit cards have **CSV** and **JSON** buttons that download the current filters.

- Exports are streamed as they are read, limited to 10 per minute per user (`RateLimit:ExportsPerMinute`).
- An export holds at most 10 000 rows, newest first (`Exports:MaxRows` changes the limit). A longer one is cut: the response has `X-Export-Truncated: true`, and the JSON has `"truncated": true`. Narrow the filters or the dates to get the rest.
- **CSV:**
  - UTF-8 with a byte order mark, so spreadsheets read accents correctly, and quoted according to RFC 4180.
  - A cell that starts with `=`, `+`, `-`, `@`, a tab or a carriage return gets a leading apostrophe, so a spreadsheet shows it as text instead of running it as a formula.
  - Incident text is untrusted data.
- **JSON:** `{ "exportedAt", "truncated", "items": [...] }` with the raw text, without the apostrophes.
- **Columns:**
  - Incidents: `id, project, title, description, severity, status, service, source, assignee, origin, occurredAt, createdAt, resolvedAt`.
  - Audit trails: `id, createdAt, actorEmail, action, targetType, targetId, details` (details as JSON text).

## Editing a report

On an incident's **Report** tab, **Report text** holds the report's Markdown, the text that is downloaded and printed. Project owners and members can **Edit text**. The structured report above it, with its evidence references, stays as the investigation generated it.

- **Versions:** each save is a new version. **History** lists every version with who saved it and when, plus the generated one, and **Restore** saves an older version as the newest. Nothing is overwritten or deleted.
- **Concurrent edits:** if someone saved while you were editing, your save is refused (409) and you reload first.
- **Display:** the text is shown as plain text and downloaded as a file, never rendered as HTML.
- **Downloads:** **Download text** serves the current version. `report.md?version=generated` serves the original.
- **Audit:** each save is recorded in the project's audit trail as `report.edited`, with lengths, without the text.
- **Limits:** the text can be up to 200 000 characters.

API: `PUT /api/v1/incidents/{id}/report/markdown` with `{ "markdown", "baseRevisionId" }`. `baseRevisionId` is the `revisionId` you started from, or `null` for the generated text. `GET .../report/revisions` lists the versions, and `GET .../report/revisions/{id|generated}` returns one.

A new investigation writes a new report, which starts again from its own generated text. The earlier report and its versions are kept with the earlier investigation.

## Not supported yet

- Keys limited to chosen projects, administrator keys for `/admin/*`, and OAuth clients.
- Editing the structured report (hypotheses, timeline). Only the text is edited.
- Exports of evidence and investigations. The report download covers them for each incident.
