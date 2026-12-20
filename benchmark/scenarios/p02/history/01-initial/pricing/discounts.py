from decimal import Decimal


def bulk_rate(prices: list[Decimal]) -> Decimal:
    """Discount rate for a basket: 10% from 10 items, 5% from 5."""
    count = len(prices)
    if count >= 10:
        return Decimal("0.10")
    if count >= 5:
        return Decimal("0.05")
    return Decimal("0")
