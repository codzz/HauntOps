# Models

Only triage uses a model. This page covers the providers HauntOps can call, model profiles, fallbacks, projects' own models, and usage and cost. Choosing the installation's model is described in [operations.md](operations.md#choosing-the-model).

## Providers

| Provider | Endpoint field | Key |
|---|---|---|
| OpenAI, Google Gemini, OpenRouter, Ollama, vLLM, LM Studio, other OpenAI-compatible servers | The server's URL (fixed for OpenAI, Gemini and OpenRouter) | API key; optional for local servers |
| Anthropic | None (Anthropic's Messages API) | API key |
| Azure OpenAI | Resource URL, plus an API version; the model is the deployment name | API key |
| Amazon Bedrock | AWS region, such as `us-east-1` | A [Bedrock API key](https://docs.aws.amazon.com/bedrock/latest/userguide/api-keys.html). Calls use the Converse API. |
| Google Vertex AI | Region, such as `us-central1` | A service account key (JSON) with the Vertex AI User role. The key's `project_id` is the project called. |

HauntOps calls Bedrock and Vertex over HTTPS without their SDKs. For Vertex it signs a token request with the service account's key and caches the access token until a minute before it expires. Bedrock with IAM access keys (SigV4 signing) is not supported yet; use a Bedrock API key.

Keys are encrypted with `HAUNTOPS_ENCRYPTION_KEY` before they are stored and are never shown again. Only the last four characters are displayed, or "service account" for a Vertex key. A stored key belongs to the server it was entered for: after you change a model's provider or the server in its address, enter the new server's key (a keyless local server needs none, and the old key is deleted).

## Model profiles

Under **Settings → Model profiles**, administrators add named models. Each has its own provider, model, endpoint, key and prices. Saving a profile tests it with one small request, and **Test** checks it again later. A profile is used in two ways:

- **as a fallback** for the installation, and
- **as a project's own model**, chosen by the project's owners.

Deleting a profile removes it from the fallbacks and returns projects that used it to the installation model.

## Fallbacks

Under **Settings → AI model provider**, administrators choose up to five fallback models, in order. When the first model cannot answer, triage tries the next one. That covers a missing or wrong key, an unreachable server, an error answer such as a refused request or rate limiting (any HTTP error), and an answer with no message content. A reply that arrives but fails validation is not a reason to switch models. A profile that is both the project's model and a fallback is tried once. Two profiles for the same model with different keys are both tried, so a second account can cover the first one's quota. An unexpected error in one model also moves on to the next.

The triage output records which models were tried first and why each one could not answer, in `modelCall.attempts`. When every model fails, triage reports each reason, and the investigation goes on with the deterministic stages.

Replay mode replays recordings only. It calls no model, so it ignores fallbacks and projects' own models.

## A project's own model

On a project's page, its owners choose **AI model**: the installation model or one of the profiles. They see profile names only, never endpoints or keys. Other members see which model is used. The change is recorded in the project's audit trail.

A project with its own model tries that model first, then the installation's fallbacks. The installation model itself is not added after it: a project may choose its own model to keep incidents with one provider. To use the installation model as a fallback anyway, add it as a profile and list it among the fallbacks.

## Usage and cost

The worker writes one record for every live model call: the project, the investigation, the model, the profile, and the input and output tokens the provider reported. Replayed runs cost nothing and are not counted.

Cost is tokens × the price per million tokens, using the prices on the model that answered, rounded to six decimal places. A call has no cost when its model has no prices, or when the provider reported no token counts. Reports show such calls as "cost unknown" and never count them as zero.

- **Settings → Model usage** (administrators): calls, tokens and cost for the last 7, 30 or 90 days, by model and by project. `GET /api/v1/admin/model/usage?days=30` (1 to 365).
- **A project's page** (members): the same for that project. `GET /api/v1/projects/{id}/model/usage?days=30`.

Prices are what you enter. HauntOps does not look them up, so check them against your provider's price list.

## Not supported yet

- Bedrock with IAM access keys (SigV4), and Vertex AI express-mode API keys.
- Budgets and alerts on cost.
- A different model per agent. Only triage uses a model.
- Bedrock and Vertex are tested against fake servers only, not against the real services.
