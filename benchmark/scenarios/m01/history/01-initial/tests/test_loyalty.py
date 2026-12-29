import httpx

from loyalty import points
from loyalty.badges import badge


def test_points_are_read(monkeypatch):
    def fake_get(self, url, **_):
        return httpx.Response(200, json={"points": 120}, request=httpx.Request("GET", url))

    monkeypatch.setattr(httpx.Client, "get", fake_get)
    assert points.points_for("http://loyalty.test", "test", "c-1") == 120


def test_a_thousand_points_are_gold():
    assert badge(1000) == "gold"
