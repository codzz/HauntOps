import httpx
import pytest

from payments import payclient


def respond(status, body=None):
    def fake_post(url, json, timeout):
        return httpx.Response(status, json=body or {}, request=httpx.Request("POST", url))
    return fake_post


def test_successful_charge(monkeypatch):
    monkeypatch.setattr(payclient.httpx, "post", respond(201, {"id": "ch_1"}))
    assert payclient.charge(500, "tok") == "ch_1"


def test_provider_errors_are_reported(monkeypatch):
    monkeypatch.setattr(payclient.httpx, "post", respond(503))
    with pytest.raises(payclient.ProviderError):
        payclient.charge(500, "tok")
