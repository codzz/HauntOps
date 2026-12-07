# Phase 2: Pulling logs and metrics — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** At investigation time, HauntOps reads logs from Grafana Loki, Elastic and Azure Monitor and metrics from Prometheus, so a project does not have to push its logs first.

**Architecture:** Owners configure each source on the Integrations page (four new integration kinds, credential optional except Azure Monitor). The worker's log stage first pulls the window's records from every configured log source into `log_records` (flagged `pulled`, de-duplicated by source record id), then runs the unchanged log investigator, so the code investigator and analyst see pulled records exactly like pushed ones. A new `metrics_investigator` stage runs owner-written PromQL templates over the window and turns clear changes into `Metric` evidence.

**Tech Stack:** ASP.NET Core 10 / EF Core 10, Python 3.12 worker (httpx, pytest), Next.js 16, Playwright.

**Spec:** `docs/superpowers/plans/2026-12-06-roadmap.md` (Phase 2 row, "Decisions that apply to every phase", "What each later plan must settle first").

## Global Constraints

- Outbound requests to user-entered hosts: HTTPS only; private, loopback and link-local addresses refused unless `HAUNTOPS_ALLOW_PRIVATE_HOSTS=true`. API: `OutboundGuard.CheckAsync` on save and test, `integrations` HttpClient (guarded handler). Worker: `check_url` + `guarded_transport`.
- Credentials: integrations table, encrypted, write-only, last four characters shown. Non-secret settings in `Integration.Config` JSON.
- Read only: Loki `query_range`, Elastic `_search`, Log Analytics `query`, Prometheus `query_range` / `buildinfo`. Nothing else is called.
- Evidence rules: pulled data cites its source; a source that cannot be reached becomes a limitation, never a guess; pulled text is untrusted data and is redacted like pushed text.
- No real-account verification is claimed. Every adapter is tested against a fake HTTP server answering like the real API.
- Commits as Ajith joseph; no mention of Claude anywhere; never stage `.claude`, `apps/web/video/`, `docs/video/`, `controls.spec.ts`.

## Decisions (my calls)

- **Pulled records are stored in `log_records`** with a new `pulled boolean NOT NULL DEFAULT false` column, `source` = `loki` / `elastic` / `azure-monitor`, `source_record_id` = a stable hash of (timestamp, stream/labels, line) so re-running an investigation inserts nothing twice (`ON CONFLICT DO NOTHING` on the existing unique index). Downstream stages need no change. **Detection ignores pulled records** (`AND NOT pulled` in every detection query), otherwise an investigation could open new incidents from its own pull.
- **New kinds use one `settings` object** in the save request instead of more top-level fields: `SaveIntegrationRequest` gains `JsonElement? Settings`, validated per kind into `Config`.
- **Authentication** for Prometheus, Loki and Elastic: `auth` = `none` | `bearer` | `basic` (secret `user:password`) | `apiKey` (Elastic only, sent as `Authorization: ApiKey <secret>`). With `none` no credential is stored and the connection test still runs. Azure Monitor: client-credentials sign-in (tenant id, client id, client secret) against `login.microsoftonline.com`, then `api.loganalytics.io`; those hosts are fixed, so no guard check (the guard still applies to user-entered hosts).
- **One placeholder, `{services}`**, in every query template. Services are the reported service plus its previous names, or every project service when none was reported. Loki/Prometheus get an escaped regex alternation (`checkout|payments`), KQL gets a quoted list (`"checkout","payments"`). Names are escaped for the target language; when there are no services the placeholder becomes `.+` (regex) or the `where` filter is dropped by the owner's query (KQL gets an empty list and the default query treats an empty list as "all").
- **Caps:** at most 5000 records per log source per investigation (log a truncation limitation), at most 10 Prometheus queries, 10 series per query, 240 points per series.
- **Metric change rule:** anchor = incident start (else window start + one third). Baseline = median before the anchor; peak = max at or after it. A change is reported when `peak >= 2 * baseline` and `peak - baseline >= 0.05 * max(peak, 1e-9)`, or baseline is 0 and peak > 0. Reported as "rose from X to Y at T", a time correlation only.
- **The analyst does not score metric evidence yet**; it appears in the evidence list and report. Listed as a known limitation in the docs.
- **Loki and Elastic level/service mapping:** Loki uses labels `serviceLabel` (default `service_name`) and `levelLabel` (default `level`), falling back to `level`/`msg`/`message`/`request_id`/`trace_id` keys of a JSON line; Elastic uses configurable field names defaulting to ECS (`@timestamp`, `message`, `log.level`, `service.name`, `trace.id`). Unknown levels map to `Info`.

## Review Focus

1. A source that answers with HTML (a sign-in page) or malformed JSON: a limitation naming the source, never a crash or a failed job.
2. Service names containing regex or quote characters: escaped, never able to change the query.
3. Re-running the same investigation: no duplicate `log_records`.
4. A pulled record never opens or links a detection incident.
5. A Prometheus query returning a scalar/string result type or `NaN`/`+Inf` values: ignored with a note.

---

### Task 1: Schema — new kinds, `Metric` evidence, pulled log records

**Files:**
- Modify: `services/api/HauntOps.Domain/Enums.cs`, `services/api/HauntOps.Domain/Entities.cs` (LogRecord.Pulled), `services/api/HauntOps.Infrastructure/Persistence/HauntOpsDbContext.cs`, `services/api/HauntOps.Api/Investigations/EvidenceEndpoints.cs`, `contracts/evidence-item.schema.json`, generated contracts, `apps/web/src/lib/types.ts`
- Create: migration `LogSourcesAndMetrics`
- Modify: `services/ai-worker/hauntops_worker/detection.py` (four `log_records` reads)
- Test: `services/ai-worker/tests/test_detection_pulled.py`

**Interfaces:** Produces `IntegrationKind.{Prometheus, Loki, Elastic, AzureMonitor}`, `EvidenceType.Metric`, column `log_records.pulled`.

- [ ] Write `test_pulled_records_never_open_an_incident`: insert 50 error records with `pulled=true` for an enabled project; run a detection cycle; assert no detection and no incident. Run it: FAIL (column missing).
- [ ] Add the enums, `Pulled` property (default false), migration, `Metric` mapping in EvidenceEndpoints and the contract enum; regenerate contracts (`scripts/generate-contracts.ps1`); add `AND NOT pulled` to every detection read.
- [ ] Run the test and the detection tests: PASS. Run API tests that check schema export (`scripts/export-schema.ps1 -Check` if present).
- [ ] Commit `feat: pulled log records, Metric evidence and the observability integration kinds`.

### Task 2: API — save and test Prometheus, Loki, Elastic, Azure Monitor

**Files:**
- Modify: `services/api/HauntOps.Api/Integrations/IntegrationEndpoints.cs`, `ConnectionTester.cs`
- Create: `services/api/HauntOps.Api/Integrations/ObservabilitySettings.cs` (per-kind validation → config, auth header builder)
- Test: `services/api/HauntOps.Tests/ObservabilityIntegrationTests.cs`

**Interfaces:**
- `ObservabilitySettings.Validate(IntegrationKind kind, JsonElement? settings, string? secret, bool hasStoredSecret) -> (Dictionary<string,string[]> Errors, object Config)`
- `ObservabilitySettings.Apply(HttpRequestMessage request, string auth, string? secret)`
- Config shapes: Prometheus `{baseUrl, auth, queries:[{name, query}]}`; Loki `{baseUrl, auth, query, serviceLabel, levelLabel}`; Elastic `{baseUrl, auth, index, fields:{timestamp,message,level,service,requestId}}`; AzureMonitor `{tenantId, clientId, workspaceId, query}`.

Tests (each through HTTP with a stubbed `integrations` handler, as `RepositoryHostIntegrationTests` does):
- [ ] `Loki_saves_without_a_credential_when_auth_is_none_and_tests_with_buildinfo` (test calls `GET {baseUrl}/loki/api/v1/labels`, Connected).
- [ ] `Prometheus_requires_at_least_one_query_and_at_most_ten`.
- [ ] `Basic_auth_needs_user_colon_password`; `ApiKey_auth_is_only_for_Elastic`.
- [ ] `A_private_base_url_is_refused_on_save_with_the_switch_named`.
- [ ] `Elastic_test_reports_a_missing_index` (404 on `GET {baseUrl}/{index}/_count`).
- [ ] `Azure_Monitor_requires_tenant_client_workspace_and_secret`; `Azure_Monitor_test_signs_in_then_queries` (token POST, then `GET /v1/workspaces/{id}/query?query=print 1`).
- [ ] `A_sign_in_page_instead_of_JSON_is_reported_not_thrown`.
- [ ] Run RED, implement (optional secret for the three kinds when `auth = none`; test endpoint no longer requires a stored secret for them; `RefusedAsync` re-check of baseUrl at test), run GREEN and the full API suite.
- [ ] Commit `feat: save and test Prometheus, Loki, Elastic and Azure Monitor connections`.

### Task 3: Worker — log source adapters

**Files:**
- Create: `services/ai-worker/hauntops_worker/logsources/__init__.py`, `base.py`, `loki.py`, `elastic.py`, `azure_monitor.py`, `query.py` (placeholder rendering)
- Test: `services/ai-worker/tests/test_log_sources.py`

**Interfaces:**
- `base.PulledRecord(logged_at: datetime, level: str, service: str, message: str, request_id: str | None, source_record_id: str)` (frozen)
- `base.PullResult(source: str, records: list[PulledRecord], truncated: bool, notes: list[str])`
- `base.LogPuller` protocol: `name: str`, `pull(start: datetime, end: datetime, services: list[str], limit: int) -> PullResult`; raises `SourceUnavailable(str)` with a user-safe message.
- `query.regex_alternation(services) -> str`, `query.kql_list(services) -> str`, `query.render(template, value) -> str`
- `open_log_pullers(conn, project_id, key, allow_private) -> tuple[list[LogPuller], list[str]]` (pullers, notes for sources that could not be opened, e.g. undecryptable secret).

Tests with `httpx.MockTransport` fakes:
- [ ] `test_loki_maps_streams_to_records_with_labels_and_json_lines`, `test_loki_marks_truncation_at_the_limit`
- [ ] `test_elastic_maps_ecs_fields_and_custom_fields`
- [ ] `test_azure_monitor_signs_in_and_maps_columns`
- [ ] `test_regex_and_kql_escaping_cannot_break_out` (service `a"|.*` stays literal)
- [ ] `test_html_answer_raises_source_unavailable`, `test_private_host_refused_unless_allowed`
- [ ] `test_source_record_id_is_stable_across_pulls`
- [ ] RED, implement, GREEN; commit `feat: read logs from Loki, Elastic and Azure Monitor`.

### Task 4: Worker — pull before the log investigation

**Files:**
- Modify: `services/ai-worker/hauntops_worker/processor.py` (`pull_logs`, `log_node`, `load_log_rows` has_logs), `agents/log_investigator.py` (`pull_notes` parameter, pulled reliability note)
- Test: `services/ai-worker/tests/test_log_pull.py`

**Interfaces:**
- `pull_logs(conn, ctx, start, end, pullers) -> tuple[list[str], bool]` (notes, any_source_configured); inserts with `pulled = true`, `origin = 'Live'`, `ON CONFLICT DO NOTHING`.
- `investigate(..., pull_notes: list[str] = [])`: notes go to `limitations`; `NOTES_PULLED = "Read from {sources} at investigation time. Timestamps are as stored by that system."` used when any record in the group is pulled.

- [ ] `test_pulled_records_become_evidence_like_pushed_ones` (fake Loki; project with no pushed logs; status completed, error group evidence cites `loki`).
- [ ] `test_rerun_inserts_no_duplicates`.
- [ ] `test_unreachable_source_is_a_limitation_and_the_stage_completes`.
- [ ] `test_project_without_sources_or_logs_stays_unavailable` (existing behaviour kept).
- [ ] RED, implement, GREEN, full worker suite; commit `feat: pull logs from connected sources at investigation time`.

### Task 5: Worker — metrics investigator (Prometheus)

**Files:**
- Create: `contracts/metrics-investigator-output.schema.json`, `services/ai-worker/hauntops_worker/metrics/prometheus.py`, `services/ai-worker/hauntops_worker/agents/metrics_investigator.py`
- Modify: `processor.py` (node between logs and code), `apps/web/src/lib/event-labels.ts`
- Test: `services/ai-worker/tests/test_metrics_investigator.py`

**Interfaces:**
- `prometheus.PrometheusClient(base_url, auth, secret, transport=None, allow_private=False).query_range(promql, start, end, step_seconds) -> list[Series]`; `Series(labels: dict[str,str], points: list[tuple[datetime, float]])`.
- `metrics_investigator.investigate(client: PrometheusClient | None, queries: list[dict[str,str]], services: list[str], window_start, window_end, anchor) -> tuple[MetricsInvestigatorOutput, list[EvidenceDraft]]`
- Output schema: same envelope as the log investigator (`schemaVersion`, `agent: "metrics_investigator"`, `status`, `summary`, `findings`, `evidenceIds`, `missingInformation`, `limitations`, `errors`, `timeWindow`) plus `queries: [{name, series, changed}]`.
- Evidence: `type="Metric"`, `provider="metrics_investigator"`, reliability 0.85, notes "Values returned by Prometheus for the configured query. What they mean depends on the query.", `source_ref="prometheus/{name}"`, metadata `{kind:"metric_query", name, query, series:[{labels, baseline, peak, peakAt, points}]}` (points downsampled to ≤ 60).

- [ ] `test_a_rise_after_the_anchor_is_a_finding_with_evidence`, `test_flat_series_gives_no_change`, `test_zero_baseline_rise_counts`
- [ ] `test_nan_inf_and_non_matrix_results_are_noted`
- [ ] `test_no_prometheus_integration_is_unavailable`, `test_unreachable_prometheus_is_failed_with_a_reason`
- [ ] `test_series_and_point_caps`
- [ ] Graph test: `test_graph_runs_metrics_between_logs_and_code` in `test_processor.py`.
- [ ] RED, implement, regenerate contracts, GREEN, full worker suite; commit `feat: Prometheus metrics in investigations`.

### Task 6: Web — configure the four sources, show metric evidence

**Files:**
- Modify: `apps/web/src/components/integration-card.tsx` (settings fields per kind, auth select, query list for Prometheus), `apps/web/src/app/(app)/integrations/page.tsx` (new "Logs and metrics" section; remove the Planned observability row), `apps/web/src/lib/types.ts`, evidence type label where types are labelled
- Test: `apps/web/e2e/observability-integrations.spec.ts`

- [ ] e2e: owner saves Loki with auth none and sees "Saved, not tested"/check result; Prometheus query list add/remove; Planned no longer lists Prometheus, Grafana Loki, Elastic, Azure Monitor.
- [ ] Implement; `npx tsc --noEmit`, `npm run lint`, run the spec; commit `feat: configure log and metric sources in the UI`.

### Task 7: Docs

- [ ] `docs/observability.md` (each source: settings, auth, permissions to grant, defaults, caps, what becomes evidence, "Not checked against real accounts"); `docs/log-ingestion.md` link; CHANGELOG Unreleased; `docs/verification/gaps.md` statuses; README features, integrations table and test counts.
- [ ] Commit `docs: log and metric sources`.

### Final

- [ ] Full suites (API, worker, web tsc/lint, affected e2e), contracts and schema checks, whole-branch review on the most capable model, fixes, squash-merge on the user's go-ahead.
