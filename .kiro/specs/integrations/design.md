# Integration adapters: design

- `integrations` table: one row per project and kind (GitHub, Jira, Slack) with the AES-256-GCM ciphertext (`v1:` + base64 of nonce, ciphertext and tag), associated data `integration:{id}:{kind}`, a four-character hint, non-secret settings (Jira site, email and project key; Slack channel label) and the last check result.
- `SecretProtector` (API) and `hauntops_worker/secrets.py` (worker) share one format, checked by `testdata/secret-protector-v1.json` in both test suites.
- `ConnectionTester`: a named `HttpClient` with a 10-second timeout and `AllowAutoRedirect = false`. GitHub: `GET /repos/{owner}/{repo}`. Jira: `GET /rest/api/3/project/{key}`. Slack: never called.
- Ingestion: `api_tokens` stores SHA-256 hashes of `hops_...` tokens. OTLP records get ids from a content hash. `webhook_secrets` stores the signing secret encrypted with associated data `webhook:{projectId}`. See `docs/ingestion.md`.
- Contracts: alert webhook and log batch schemas in `contracts/`, with generated C# and Pydantic types.

## Tests
- API: `IntegrationTests.cs` (owner-only, never returns secrets, fake HTTP handler), `IngestionTests.cs` (token hashing and scope, OTLP de-duplication, signature failures, idempotency, secret rotation).
- Worker: `test_github.py`.
- E2E: saving and disconnecting a Slack webhook; creating and revoking an ingestion token.
