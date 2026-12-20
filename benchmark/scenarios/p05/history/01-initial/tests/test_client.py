import httpx

from stockclient import client


def test_fetch_stock_reads_on_hand(monkeypatch):
    def fake_get(url, timeout):
        assert url == "http://stock.test/stock/AB-1"
        return httpx.Response(200, json={"on_hand": 7}, request=httpx.Request("GET", url))

    monkeypatch.setattr(client.httpx, "get", fake_get)
    assert client.fetch_stock("AB-1", {"base_url": "http://stock.test", "timeout": 3}) == 7
