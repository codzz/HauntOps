import httpx

from quotes import pricing
from quotes.services import service_url


def test_every_service_has_an_address():
    assert service_url("pricing") != service_url("stock")


def test_the_price_is_read(monkeypatch):
    monkeypatch.setattr(pricing.httpx, "get",
                        lambda url, timeout: httpx.Response(200, json={"price": 9.5}, request=httpx.Request("GET", url)))
    assert pricing.fetch_price("A-1") == 9.5
