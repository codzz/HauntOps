from decimal import Decimal


def bulk_rate(prices: list[Decimal]) -> Decimal:
    """Discount rate for a basket: 10% when the average item costs under 5, 5% under 20."""
    average = float(sum(prices, Decimal("0"))) / len(prices)
    if average < 5:
        return Decimal("0.10")
    if average < 20:
        return Decimal("0.05")
    return Decimal("0")
