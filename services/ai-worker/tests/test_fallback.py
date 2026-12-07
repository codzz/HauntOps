"""
Fallback models, projects' own models and usage records. Profiles, keys and replies are test data; every model endpoint
is an httpx MockTransport.
"""

from __future__ import annotations

import json
import os
import uuid
from datetime import UTC, datetime
from decimal import Decimal
from typing import Any

import httpx
import psycopg
import pytest

from hauntops_worker.config import Settings
from hauntops_worker.models import ModelRequest, ModelResult, ModelUnavailable, ReplayProvider, UnavailableProvider
from hauntops_worker.models.fallback import Entry, FallbackProvider, cost_of
from hauntops_worker.models.stored import ASSOCIATED_DATA, ProviderSource, profile_associated_data
from hauntops_worker.secrets import protect

from .conftest import one, seed_job
from .test_processor import GOOD_RESPONSE, run_one

REQUEST = ModelRequest(agent="triage", system="sys", user="usr", output_schema={}, max_output_tokens=100)
KEY = os.urandom(32)


class Fixed:
    def __init__(self, model: str, *, fail: str | None = None, tokens: tuple[int, int] | None = (1000, 500)) -> None:
        self.model, self.fail, self.tokens, self.calls = model, fail, tokens, 0

    def complete(self, request: ModelRequest) -> ModelResult:
        self.calls += 1
        if self.fail:
            raise ModelUnavailable(self.fail)
        return ModelResult(content="{}", provider="test", model=self.model, origin="Live",
                           input_tokens=self.tokens[0] if self.tokens else None, output_tokens=self.tokens[1] if self.tokens else None)


def entry(label: str, provider: Any, identity: str | None = None, prices: tuple[str, str] | None = None,
          profile: str | None = None) -> Entry:
    return Entry(label=label, provider=provider, identity=identity, input_price=Decimal(prices[0]) if prices else None,
                 output_price=Decimal(prices[1]) if prices else None, profile_name=profile)


def test_the_first_available_model_answers() -> None:
    first, second = Fixed("a"), Fixed("b")
    result = FallbackProvider([entry("installation model", first), entry("backup", second)]).complete(REQUEST)
    assert result.model == "a" and result.attempts == [] and second.calls == 0


def test_an_unavailable_model_falls_back_to_the_next_and_records_why() -> None:
    result = FallbackProvider([entry("installation model", Fixed("a", fail="HTTP 503 from the model")),
                               entry("backup", Fixed("b"), prices=("3", "15"), profile="backup")]).complete(REQUEST)
    assert result.model == "b" and result.profile_name == "backup"
    assert result.attempts == [{"label": "installation model", "error": "HTTP 503 from the model"}]
    assert result.cost == pytest.approx(1000 * 3 / 1e6 + 500 * 15 / 1e6)


def test_when_every_model_fails_every_reason_is_reported() -> None:
    with pytest.raises(ModelUnavailable) as ex:
        FallbackProvider([entry("installation model", Fixed("a", fail="no key")), entry("backup", Fixed("b", fail="HTTP 429"))]).complete(REQUEST)
    assert "installation model: no key" in str(ex.value) and "backup: HTTP 429" in str(ex.value)


def test_a_fallback_that_is_the_same_model_is_not_called_twice() -> None:
    same = "profile:1"
    duplicate = Fixed("a", fail="down")
    with pytest.raises(ModelUnavailable):
        FallbackProvider([entry("installation model", Fixed("a", fail="down"), same), entry("copy", duplicate, same)]).complete(REQUEST)
    assert duplicate.calls == 0


def test_cost_is_tokens_times_price_per_million_and_unknown_without_either() -> None:
    assert cost_of(1234, 567, Decimal("2.5"), Decimal("10")) == round(1234 * 2.5 / 1e6 + 567 * 10 / 1e6, 6)
    assert cost_of(1, 1, Decimal("0.0000001"), Decimal("0")) == 0.0
    assert cost_of(None, 10, Decimal("1"), Decimal("1")) is None
    assert cost_of(10, 10, None, Decimal("1")) is None


# --- choosing the chain from the database ---

def _openai(content: str, tokens: tuple[int, int] = (100, 20)) -> dict[str, Any]:
    return {"choices": [{"message": {"content": content}}], "usage": {"prompt_tokens": tokens[0], "completion_tokens": tokens[1]}}


def _store_installation(conn: psycopg.Connection[Any], *, mode: str = "live", model: str = "install-model",
                        fallbacks: list[uuid.UUID] | None = None, prices: tuple[str, str] | None = None) -> None:
    with conn.transaction(), conn.cursor() as cur:
        cur.execute("DELETE FROM model_settings")
        cur.execute(
            """INSERT INTO model_settings (id, mode, provider, model, endpoint, api_version, secret_ciphertext, secret_hint, status,
                                           updated_at, fallback_profile_ids, input_price_per_million, output_price_per_million)
               VALUES (1, %s, 'openai-compatible', %s, 'https://install.test/v1', NULL, %s, NULL, 'NotTested', %s, %s, %s, %s)""",
            (mode, model, protect(KEY, "install-test-key", ASSOCIATED_DATA), datetime.now(UTC), fallbacks or [],
             prices[0] if prices else None, prices[1] if prices else None))


def _profile(conn: psycopg.Connection[Any], name: str, model: str, endpoint: str, prices: tuple[str, str] | None = None) -> uuid.UUID:
    pid = uuid.uuid4()
    with conn.transaction(), conn.cursor() as cur:
        cur.execute(
            """INSERT INTO model_profiles (id, name, provider, model, endpoint, secret_ciphertext, input_price_per_million,
                                           output_price_per_million, status, created_at, updated_at)
               VALUES (%s, %s, 'openai-compatible', %s, %s, %s, %s, %s, 'NotTested', now(), now())""",
            (pid, f"{name} {pid.hex[:6]}", model, endpoint, protect(KEY, f"{name}-test-key", profile_associated_data(pid)),
             prices[0] if prices else None, prices[1] if prices else None))
    return pid


def _source(settings: Settings, handler: Any) -> ProviderSource:
    return ProviderSource(environment=ReplayProvider(settings.recordings_dir), key=KEY, recordings_dir=settings.recordings_dir,
                          timeout_seconds=5, record_runs=False, transport_factory=lambda: httpx.MockTransport(handler))


def _project(conn: psycopg.Connection[Any], profile: uuid.UUID | None = None) -> uuid.UUID:
    pid = uuid.uuid4()
    with conn.transaction():
        conn.execute("INSERT INTO projects (id, name, default_branch, origin, created_at, model_profile_id) "
                     "VALUES (%s, 'test project', 'main', 'Demo', now(), %s)", (pid, profile))
    return pid


@pytest.fixture
def clean(conn: psycopg.Connection[Any]) -> psycopg.Connection[Any]:
    with conn.transaction():
        conn.execute("DELETE FROM model_settings")
        conn.execute("UPDATE projects SET model_profile_id = NULL")
        conn.execute("DELETE FROM model_profiles")
    return conn


def test_a_projects_own_model_is_used_before_the_installation_model(clean: psycopg.Connection[Any], settings: Settings) -> None:
    seen: list[httpx.Request] = []
    _store_installation(clean)
    profile = _profile(clean, "Team model", "team-model", "https://team.test/v1", prices=("1", "2"))
    provider = _source(settings, lambda r: (seen.append(r), httpx.Response(200, json=_openai("{}")))[1]).for_project(clean, _project(clean, profile))
    result = provider.complete(REQUEST)
    assert seen[-1].url.host == "team.test" and seen[-1].headers["authorization"] == "Bearer Team model-test-key"
    assert result.model == "team-model" and result.profile_name.startswith("Team model")
    assert result.cost == pytest.approx(100 * 1 / 1e6 + 20 * 2 / 1e6)


def test_a_project_whose_model_was_deleted_uses_the_installation_model(clean: psycopg.Connection[Any], settings: Settings) -> None:
    seen: list[httpx.Request] = []
    _store_installation(clean)
    profile = _profile(clean, "Gone", "gone-model", "https://gone.test/v1")
    project = _project(clean, profile)
    with clean.transaction():
        clean.execute("DELETE FROM model_profiles WHERE id = %s", (profile,))
    _source(settings, lambda r: (seen.append(r), httpx.Response(200, json=_openai("{}")))[1]).for_project(clean, project).complete(REQUEST)
    assert seen[-1].url.host == "install.test"


def test_the_installation_falls_back_in_the_administrators_order(clean: psycopg.Connection[Any], settings: Settings) -> None:
    seen: list[str] = []
    first = _profile(clean, "First backup", "first", "https://first.test/v1")
    second = _profile(clean, "Second backup", "second", "https://second.test/v1")
    _store_installation(clean, fallbacks=[first, second])

    def handler(r: httpx.Request) -> httpx.Response:
        seen.append(r.url.host)
        return httpx.Response(503) if r.url.host in ("install.test", "first.test") else httpx.Response(200, json=_openai("{}"))

    result = _source(settings, handler).for_project(clean, _project(clean)).complete(REQUEST)
    assert seen == ["install.test", "first.test", "second.test"]
    assert result.model == "second" and [a["label"] for a in result.attempts] == ["installation model", result.attempts[1]["label"]]
    assert result.attempts[1]["label"].startswith("First backup")


def test_replay_mode_ignores_projects_models_and_fallbacks(clean: psycopg.Connection[Any], settings: Settings) -> None:
    backup = _profile(clean, "Backup", "b", "https://b.test/v1")
    _store_installation(clean, mode="replay", fallbacks=[backup])
    assert isinstance(_source(settings, lambda r: httpx.Response(500)).for_project(clean, _project(clean, backup)), ReplayProvider)


def test_a_profile_key_that_cannot_be_read_is_a_reason_not_a_crash(clean: psycopg.Connection[Any], settings: Settings) -> None:
    _store_installation(clean)
    profile = _profile(clean, "Broken", "m", "https://broken.test/v1")
    with clean.transaction():
        clean.execute("UPDATE model_profiles SET secret_ciphertext = 'v1.not-a-ciphertext' WHERE id = %s", (profile,))
    seen: list[str] = []
    provider = _source(settings, lambda r: (seen.append(r.url.host), httpx.Response(200, json=_openai("{}")))[1]).for_project(
        clean, _project(clean, profile))
    # With no fallbacks configured, nothing is sent to the installation model either: the project chose its model.
    with pytest.raises(ModelUnavailable, match="key cannot be used"):
        provider.complete(REQUEST)
    assert seen == []


# --- usage records ---

def test_each_successful_live_call_leaves_one_usage_row_with_tokens_and_cost(conn: psycopg.Connection[Any], settings: Settings) -> None:
    ids = seed_job(conn)
    reply = json.dumps(GOOD_RESPONSE)
    live = Fixed("priced-model", tokens=(2000, 300))
    live.complete = lambda request: ModelResult(content=reply, provider="test", model="priced-model", origin="Live",  # type: ignore[method-assign]
                                                input_tokens=2000, output_tokens=300)
    provider = FallbackProvider([entry("installation model", UnavailableProvider("installation down")),
                                 entry("Backup", live, prices=("2", "8"), profile="Backup")])
    run_one(conn, settings, provider)
    row = one(conn, "SELECT * FROM model_usage WHERE investigation_id = %s", ids["investigation"])
    assert (row["project_id"], row["agent"], row["model"], row["profile_name"]) == (ids["project"], "triage", "priced-model", "Backup")
    assert (row["input_tokens"], row["output_tokens"]) == (2000, 300) and float(row["cost"]) == pytest.approx(0.0064)
    output = one(conn, "SELECT output FROM agent_runs WHERE investigation_id = %s AND agent_name = 'triage'", ids["investigation"])["output"]
    call = output["modelCall"]
    assert call["attempts"] == [{"label": "installation model", "error": "installation down"}]
    assert (call["inputTokens"], call["outputTokens"], call["cost"], call["profileName"]) == (2000, 300, pytest.approx(0.0064), "Backup")


def test_replayed_runs_leave_no_usage_rows(conn: psycopg.Connection[Any], settings: Settings) -> None:
    ids = seed_job(conn)
    run_one(conn, settings, ReplayProvider(settings.recordings_dir))
    assert one(conn, "SELECT count(*) AS n FROM model_usage WHERE investigation_id = %s", ids["investigation"])["n"] == 0


# --- review fixes ---

def test_a_second_account_for_the_same_model_is_still_tried(clean: psycopg.Connection[Any], settings: Settings) -> None:
    # Same provider, model and endpoint, but another key: the usual reason for a fallback is another account's quota.
    seen: list[str] = []
    backup = _profile(clean, "Other account", "install-model", "https://install.test/v1")
    _store_installation(clean, fallbacks=[backup])

    def handler(r: httpx.Request) -> httpx.Response:
        seen.append(r.headers["authorization"])
        return httpx.Response(429) if r.headers["authorization"] == "Bearer install-test-key" else httpx.Response(200, json=_openai("{}"))

    result = _source(settings, handler).for_project(clean, _project(clean)).complete(REQUEST)
    assert seen == ["Bearer install-test-key", "Bearer Other account-test-key"]
    assert result.profile_name and result.profile_name.startswith("Other account")


def test_a_projects_model_that_is_also_a_fallback_is_tried_once(clean: psycopg.Connection[Any], settings: Settings) -> None:
    seen: list[str] = []
    profile = _profile(clean, "Team", "team-model", "https://team.test/v1")
    _store_installation(clean, fallbacks=[profile])
    provider = _source(settings, lambda r: (seen.append(r.url.host), httpx.Response(503))[1]).for_project(clean, _project(clean, profile))
    with pytest.raises(ModelUnavailable):
        provider.complete(REQUEST)
    assert seen == ["team.test"]


class Broken:
    def complete(self, request: ModelRequest) -> ModelResult:
        raise KeyError("candidates")


def test_an_unexpected_error_in_one_model_falls_back_instead_of_failing_the_stage() -> None:
    result = FallbackProvider([entry("installation model", Broken()), entry("backup", Fixed("b"))]).complete(REQUEST)
    assert result.model == "b"
    assert result.attempts[0]["label"] == "installation model" and "KeyError" in result.attempts[0]["error"]
