# Integrations

Integrations are optional and belong to a project. Project members see their status; owners configure, test and disconnect them on the Integrations page or through the API.

| Integration | Credential | Permission needed | Test connection |
|---|---|---|---|
| GitHub | fine-grained personal access token | Contents: read, Metadata: read on the project's repository | `GET /repos/{owner}/{repo}`; reports visibility, and warns when the token can also write |
| Jira | account email + API token, site `https://<site>.atlassian.net`, project key | create issues in that project | `GET /rest/api/3/project/{key}` |
| Slack | incoming webhook URL (`https://hooks.slack.com/services/...`) | one channel | none: a webhook has no read-only check and a test would post a message, so the result says "Not tested" |
| GitHub Actions, GitLab CI, Azure Pipelines, Jenkins | the repository host's token for the first three; `user:token` for Jenkins | read build history | see [deployments.md](deployments.md) |
| Prometheus, Grafana Loki, Elastic, Azure Monitor | optional for the first three (bearer, basic or Elastic API key); a client secret for Azure Monitor | read access | see [observability.md](observability.md) |

GitLab and Azure DevOps tokens work the same way as GitHub's ([repositories.md](repositories.md)). The repository comes from the project's repository URL, which must be on that host (`github.com` or your GitHub Enterprise server for GitHub). Once the token is saved, discovery and investigations read the repository through it ([repositories.md](repositories.md)). The worker needs the same `HAUNTOPS_ENCRYPTION_KEY` as the API; Compose passes it to both.

## API

- `GET /api/v1/projects/{id}/integrations` lists all kinds with `configured`, status, last check and the credential hint.
- `PUT /api/v1/projects/{id}/integrations/{github|gitlab|azuredevops|jira|slack|prometheus|loki|elastic|azuremonitor|githubactions|gitlabci|azurepipelines|jenkins}` saves settings. The log, metric and CI/CD sources take their settings in a `settings` object ([observability.md](observability.md), [deployments.md](deployments.md)). The `secret` field is required the first time and optional afterwards (empty keeps the stored one). Any change resets the status to "not tested".
- `POST .../{kind}/test` runs the check above with the stored credential and stores the result.
- `DELETE .../{kind}` removes the integration and its stored credential.

## How credentials are stored

- Encrypted with AES-256-GCM using `HAUNTOPS_ENCRYPTION_KEY` (32 random bytes, base64) before they reach the database. The ciphertext is bound to its integration row and kind, so it cannot be moved to another row.
- Never returned by the API: responses show the last four characters only. Never written to logs, events or prompts.
- If `HAUNTOPS_ENCRYPTION_KEY` is missing, integrations can be viewed but not saved, and the page says why. A malformed key stops the API at startup.
- Keep the key with your database backups. Credentials saved with one key cannot be read with another; to replace the key without entering them again, see [Changing the encryption key](operations.md#changing-the-encryption-key).

## Outbound requests

Connection tests, approved actions and Slack notifications use one HTTP client with a 10-second timeout and no redirect following. Jira site URLs must be Atlassian Cloud hosts. Prometheus, Loki, Elastic, Jenkins and self-hosted repository servers can be any public HTTPS host, and a private one only with `HAUNTOPS_ALLOW_PRIVATE_HOSTS=true`. The rules, the worker's timeouts and everything that is sent are listed in [security.md](security.md#outbound-requests). Response bodies are not logged.

The model provider is not a project integration: administrators set it in Settings or in `.env` ([models.md](models.md)).
