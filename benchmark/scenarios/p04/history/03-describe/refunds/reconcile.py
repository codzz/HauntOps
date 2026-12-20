from decimal import Decimal


def matches(refunded: Decimal, settled: Decimal) -> bool:
    return refunded == settled


def describe(refunded: Decimal, settled: Decimal) -> str:
    return f"refunded {refunded}, settled {settled}"
