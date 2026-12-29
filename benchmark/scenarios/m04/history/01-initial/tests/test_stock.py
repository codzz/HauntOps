import httpx

from stocklevels import stock
from stocklevels.labels import stock_label


def test_the_level_is_read(monkeypatch):
    def fake_get(url, timeout):
        assert url.endswith("/levels/A")
        return httpx.Response(200, json={"level": 7}, request=httpx.Request("GET", url))

    monkeypatch.setattr(stock.httpx, "get", fake_get)
    assert stock.stock_level("A") == 7


def test_nothing_left_is_sold_out():
    assert stock_label(0) == "sold out"
