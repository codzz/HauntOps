import httpx

from stocklevels.addresses import address_of


def stock_level(sku: str) -> int:
    response = httpx.get(f"{address_of('supplier')}levels/{sku}", timeout=10)
    return int(response.json()["level"])
