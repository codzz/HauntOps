import pytest

from shop.orders import OrderNotFound, find_order
from shop.pages import order_page


def test_an_order_is_found_and_shown():
    order = {"id": "o-1", "lines": ["a", "b"]}
    page = order_page(find_order({"o-1": order}, "o-1"))
    assert page["id"] == "o-1" and page["lines"] == 2


def test_a_missing_order_is_reported():
    with pytest.raises(OrderNotFound):
        find_order({}, "o-2")
