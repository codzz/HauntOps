import httpx

from stocksync import sync


def test_levels_are_read_for_every_sku(monkeypatch):
    def fake_get(url, headers, timeout):
        return httpx.Response(200, json={"level": len(url)}, request=httpx.Request("GET", url))

    monkeypatch.setattr(sync.httpx, "get", fake_get)
    assert set(sync.sync_stock("http://supplier.test", "test", ["A", "B"])) == {"A", "B"}
