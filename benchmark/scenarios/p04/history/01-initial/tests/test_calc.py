from decimal import Decimal

from refunds.calc import refund_total

LINES = [(1, Decimal("0.35")), (1, Decimal("0.35")), (1, Decimal("0.35"))]


def test_full_refund():
    assert refund_total(LINES, Decimal("1")) == Decimal("1.05")


def test_half_refund_matches_the_payment_provider():
    # The provider settles half of 1.05 as 0.53.
    assert refund_total(LINES, Decimal("0.5")) == Decimal("0.53")
