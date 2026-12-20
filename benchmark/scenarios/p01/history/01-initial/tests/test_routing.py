from shop.routing import pick_warehouse


def test_default_region():
    assert pick_warehouse("IE") == "WH-DUB"


def test_central_europe_ships_from_frankfurt():
    assert pick_warehouse("DE") == "WH-FRA"
