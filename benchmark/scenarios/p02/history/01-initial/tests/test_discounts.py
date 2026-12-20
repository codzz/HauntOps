from decimal import Decimal

from pricing.discounts import bulk_rate


def test_expensive_items_get_no_discount():
    assert bulk_rate([Decimal("50")]) == Decimal("0")


def test_empty_basket_has_no_discount():
    assert bulk_rate([]) == Decimal("0")
