import time

_CACHE: dict[str, tuple[float, int]] = {}


def remember(sku: str, value: int) -> None:
    _CACHE[sku] = (time.monotonic(), value)
