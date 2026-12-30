# Search

`GET /api/v1/search?q=<text>[&projectId=<id>][&kind=<kind>][&skip=<n>][&take=<n>]` searches incidents (title, description, resolution note) and evidence (title, summary, excerpt) with PostgreSQL full-text search. The web app has a Search page.

- **Scope:** only projects the caller belongs to. A `projectId` the caller cannot access returns 404.
- **Matching:** `websearch_to_tsquery('english', q)`, so word forms match ("timeout" finds "timeouts"), quotes search a phrase and `-word` excludes a word. Any input is valid; it is passed as a parameter, never concatenated into SQL.
- **Ranking:** `ts_rank`, with titles weighted above descriptions and summaries, and excerpts lowest.
- **Snippets:** `ts_headline` marks matches with `⟦` and `⟧`. Snippets are untrusted text; the web app turns the marks into `<mark>` elements without rendering HTML.
- **Limits:** `q` must be 2 to 200 characters; at most 50 results per type (default 20).

Storage: generated `search_vector` columns with GIN indexes on `incidents` and `evidence`, created by the `FullTextSearch` migration. PostgreSQL keeps them up to date; there is no separate index service.
