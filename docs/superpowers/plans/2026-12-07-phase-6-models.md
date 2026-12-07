# Phase 6: Models, implementation plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Administrators define several models; each project can use its own; an investigation falls back to the next model when one is unavailable; every model call records its tokens and cost; Amazon Bedrock and Google Vertex AI work as providers.

**Architecture:** One new concept, the **model profile**: a named model with provider, endpoint, key and prices, stored encrypted like the installation model in `model_settings`. The installation model stays as today. `model_settings` gains an ordered list of fallback profile ids and its own prices. `projects.model_profile_id` lets a project use a profile instead of the installation model. The worker builds a `FallbackProvider` from the project's model (or the installation model) followed by the fallbacks, tries them in order on `ModelUnavailable`, and writes a `model_usage` row per successful call. Bedrock and Vertex are two more wire protocols in `LiveProvider` and in the API's connection tester.

**Tech Stack:** Python worker (httpx, `cryptography` already a dependency), ASP.NET Core 10 API, EF Core 10, Next.js web app, xUnit, pytest, Playwright.

**Spec:** `docs/superpowers/plans/2026-12-06-roadmap.md`, Phase 6 rows.

## Global Constraints

- Fallback is an ordered list tried on `ModelUnavailable` (roadmap). Invalid JSON from a model is not a reason to fall back (the triage retries cover it).
- Cost is tokens times a per-model price that administrators enter, per million input and output tokens. There is no built-in price list. Without prices the cost is unknown, never zero.
- Replay mode stays replay: no fallback to live models, no cost.
- Keys are encrypted with `HAUNTOPS_ENCRYPTION_KEY` (associated data per profile id), write-only, shown as the last four characters.
- Project owners choose among profiles; they never see endpoints or keys. Only administrators create or edit profiles.
- Every attempt that failed over is recorded in the triage output's `modelCall` and in the report's limitations.
- No Claude references anywhere.

**Ruling (deviation from the roadmap):** "Bedrock and Vertex add their SDK dependencies to the worker" is replaced by plain HTTPS. Bedrock uses a Bedrock API key (bearer token) with the Converse API. Vertex uses a service account key: a JWT signed with `cryptography` (RS256) is exchanged for an access token. This avoids two large SDKs and works the same in the API's C# tester. Cost if wrong: installations that only allow IAM access keys (SigV4) cannot use Bedrock until SigV4 is added.

## Review Focus

1. A profile deleted while a project uses it: the project returns to the installation model, never an error.
2. A fallback that is the same model as the primary is not tried twice.
3. Tokens missing from a provider's answer: usage is recorded with unknown tokens and unknown cost.
4. A Vertex service account JSON that is malformed or lacks a private key: a clear configuration error, no crash, and the key never in a message.
5. A project owner cannot reach profile endpoints or keys, and cannot pick a profile id that does not exist.

---

### Task 1: Tokens from every provider (worker)

**Files:** `services/ai-worker/hauntops_worker/models/provider.py`; test `services/ai-worker/tests/test_model_usage.py`.

- `ModelResult` gains `input_tokens: int | None`, `output_tokens: int | None`.
- OpenAI-style: `usage.prompt_tokens` and `usage.completion_tokens`. Anthropic: `usage.input_tokens` and `usage.output_tokens`. Replay: None.
- [ ] Tests per protocol with fake transports, including an answer without `usage` (None). Fail, implement, pass. Commit `feat: the worker reads token counts from model answers`.

### Task 2: Bedrock and Vertex wire protocols (worker)

**Files:** `models/provider.py`, new `models/google.py` (service account token); tests in `test_model_usage.py` and `test_bedrock_vertex.py`.

- `provider="bedrock"`: `Endpoint` is a region (`us-east-1`) or a full https URL. POST `https://bedrock-runtime.{region}.amazonaws.com/model/{modelId}/converse` with `Authorization: Bearer <key>`. Body `system`, `messages`, `inferenceConfig {maxTokens, temperature 0}`. Content from `output.message.content[].text`; tokens from `usage.inputTokens` and `usage.outputTokens`.
- `provider="vertex"`: the key is a service account JSON; `Endpoint` is a region (default `us-central1`). `models/google.py: access_token(service_account_json, transport) -> str` signs a JWT (RS256, `scope=https://www.googleapis.com/auth/cloud-platform`, aud = `token_uri`) and exchanges it; cached until 60 s before expiry. POST `https://{region}-aiplatform.googleapis.com/v1/projects/{project_id}/locations/{region}/publishers/google/models/{model}:generateContent` with `systemInstruction`, `contents`, `generationConfig {temperature 0, maxOutputTokens, responseMimeType application/json}`. Content from `candidates[0].content.parts[].text`; tokens from `usageMetadata.promptTokenCount` and `usageMetadata.candidatesTokenCount`.
- [ ] Tests: request shape and parsing for both; a malformed service account gives `ModelUnavailable` without the key in the message; the token is cached. Fail, implement, pass. Commit `feat: Amazon Bedrock and Google Vertex AI models`.

### Task 3: Model profiles, fallbacks and prices (API)

**Files:**
- `Entities.cs`: `ModelProfile`; `ModelSettings` gains `FallbackProfileIds` (`List<Guid>`), `InputPricePerMillion` and `OutputPricePerMillion` (`decimal?`); `Project.ModelProfileId` (`Guid?`, FK set null).
- Migration.
- `Models/ModelProfileEndpoints.cs`; `ModelConnectionTester.cs` (Bedrock, Vertex); `ModelEndpoints.cs` (fallbacks, prices).
- Test: `ModelProfileTests.cs`.

**Interfaces:**
- Admin: `GET/POST /api/v1/admin/model/profiles`, `PUT/DELETE /api/v1/admin/model/profiles/{id}`, `POST /api/v1/admin/model/profiles/{id}/test`. The DTO never carries the key, only `keyHint`.
- `PUT /api/v1/admin/model` accepts `fallbackProfileIds` (existing ids, no duplicates, at most 5), `inputPricePerMillion` and `outputPricePerMillion` (0 to 1000).
- Members: `GET /api/v1/model/profiles` → `[{ id, name }]` (names only).
- Owners: `PUT /api/v1/projects/{id}/model {profileId|null}` (audited). `ProjectDto` gains `modelProfileId` and `modelProfileName`.
- [ ] Tests: CRUD and validation; the key is never returned; test calls for Bedrock and Vertex against the fake handler; a profile used as a fallback or by a project is removed from both on delete; members see names only; owners set and clear the project model, members cannot, an unknown id gives 400. Fail, implement, pass. Commit `feat: model profiles, fallbacks and per-project models`.

### Task 4: Fallback, project models and usage (worker)

**Files:** `models/stored.py` (profiles, project model, fallbacks), new `models/fallback.py`, `processor.py`/`main.py` (provider per job), `agents/triage.py` (`modelCall` gains `attempts`, `inputTokens`, `outputTokens`, `cost`); new table `model_usage` (API migration in this task: id, project_id, investigation_id, agent, provider, model, profile_name, input_tokens, output_tokens, cost, created_at); test `test_fallback.py`.

**Interfaces:**
- `ProviderSource.for_project(conn, project_id) -> ModelProvider`.
- `FallbackProvider(entries: list[tuple[label, provider, prices]])` tries in order, skips duplicate (provider, model, endpoint), returns the first result with `attempts=[{label, error}]`, and raises `ModelUnavailable` listing every reason when all fail.
- [ ] Tests: the first available wins; an unavailable primary falls back and records why; all failing reports every reason; a project profile beats the installation model; a deleted profile falls back to the installation model; cost = tokens × price / 1e6 rounded to 6 places, None without prices or tokens; replay mode ignores fallbacks; one `model_usage` row per successful call. Fail, implement, pass. Commit `feat: investigations fall back to the next model and record tokens and cost`.

### Task 5: Usage report (API)

**Files:** `Models/ModelUsageEndpoints.cs`; test `ModelUsageTests.cs`.

- `GET /api/v1/admin/model/usage?days=30` (1 to 365) → `{ totals: { calls, inputTokens, outputTokens, cost, callsWithoutCost }, byModel: [...], byProject: [...] }`.
- `GET /api/v1/projects/{id}/model/usage?days=30` for project members: the same, for that project.
- [ ] Tests: sums, unknown costs counted apart, project isolation (404 for non-members). Fail, implement, pass. Commit `feat: model usage and cost reports`.

### Task 6: Web, docs and browser tests

**Files:**
- `apps/web/src/components/model-provider-card.tsx`: prices, fallbacks, Bedrock and Vertex presets.
- New `model-profiles-card.tsx`, `model-usage-card.tsx` (Settings, admin), `project-model-card.tsx` (project page; owners pick, members see).
- `types.ts`.
- `e2e/model-profiles.spec.ts`.
- Docs: `docs/models.md` (new), `CHANGELOG.md`, `README.md`, `.env.example` (nothing new), `gaps.md`.
- [ ] Browser tests (API answered by the test, as in model-settings.spec.ts): an admin adds a Vertex profile and a fallback; an owner picks a profile for the project; the usage card shows totals with "cost unknown" for calls without prices. Run the full suites; commit `feat: model profiles, fallbacks and usage in the web app` and `docs: models`.

## Not in this phase (recorded in gaps.md)

- SigV4 (IAM access keys) for Bedrock, Vertex express-mode API keys, budgets and alerts on cost, and per-agent models.
- Real-provider checks against Bedrock and Vertex: tested against fakes only.
