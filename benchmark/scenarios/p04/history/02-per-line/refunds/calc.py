from decimal import ROUND_HALF_UP, Decimal


def refund_total(lines: list[tuple[int, Decimal]], share: Decimal) -> Decimal:
    """Refund a share of an order, rounding each line so receipts show the same amounts."""
    return sum(((qty * price * share).quantize(Decimal("0.01"), rounding=ROUND_HALF_UP) for qty, price in lines), Decimal("0"))
