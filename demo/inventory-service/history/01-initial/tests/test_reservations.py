import pytest

from inventory.reservations import OutOfStock, reserve


def test_reserve_uses_the_requested_warehouse():
    stock = {"main": {"sku-1": 5}, "north": {"sku-1": 3}}
    result = reserve(stock, {"sku": "sku-1", "quantity": 2, "warehouse": "north"})
    assert result.warehouse == "north"
    assert stock["north"]["sku-1"] == 1


def test_reserve_defaults_to_the_main_warehouse():
    stock = {"main": {"sku-1": 5}}
    result = reserve(stock, {"sku": "sku-1", "quantity": 2})
    assert result.warehouse == "main"


def test_reserve_rejects_more_than_available():
    with pytest.raises(OutOfStock):
        reserve({"main": {"sku-1": 1}}, {"sku": "sku-1", "quantity": 2})