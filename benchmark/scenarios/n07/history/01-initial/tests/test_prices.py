from priceimport.prices import import_prices


def test_prices_are_stored_with_two_decimals():
    store = {}
    assert import_prices([{"sku": "A", "unit_price": "2.499"}], store) == 1
    assert store == {"A": 2.5}
