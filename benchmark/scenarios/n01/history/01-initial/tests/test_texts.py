import httpx
import pytest

from texts import sms
from texts.wording import delivery_text


def answer(monkeypatch, status, body):
    monkeypatch.setattr(sms.httpx, "post", lambda url, **_: httpx.Response(status, json=body, request=httpx.Request("POST", url)))


def test_a_sent_message_returns_its_id(monkeypatch):
    answer(monkeypatch, 201, {"id": "m-1"})
    assert sms.send_sms("http://sms.test", "test", "100", "hello") == "m-1"


def test_a_refused_message_is_an_error(monkeypatch):
    answer(monkeypatch, 500, {"error": "broken"})
    with pytest.raises(sms.SmsError):
        sms.send_sms("http://sms.test", "test", "100", "hello")


def test_the_text_names_the_customer_and_the_slot():
    text = delivery_text("Sam", "at noon")
    assert "Sam" in text and "at noon" in text
