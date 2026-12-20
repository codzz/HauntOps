from decimal import Decimal


def matches(refunded: Decimal, settled: Decimal) -> bool:
    return refunded == settled
