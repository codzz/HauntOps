from decimal import ROUND_HALF_UP, Decimal


def refund_total(lines: list[tuple[int, Decimal]], share: Decimal) -> Decimal:
    """Refund a share of an order: round once, on the order total."""
    total = sum((qty * price for qty, price in lines), Decimal("0"))
    return (total * share).quantize(Decimal("0.01"), rounding=ROUND_HALF_UP)
