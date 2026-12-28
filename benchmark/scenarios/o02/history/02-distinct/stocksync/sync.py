import httpx


class SupplierError(Exception):
    pass


def sync_stock(base_url: str, key: str, skus: list[str]) -> dict[str, int]:
    levels = {}
    for sku in sorted(set(skus)):
        response = httpx.get(f"{base_url}/levels/{sku}", headers={"X-Api-Key": key}, timeout=10)
        if response.status_code != 200:
            raise SupplierError(f"supplier API answered {response.status_code} {response.reason_phrase}")
        levels[sku] = int(response.json()["level"])
    return levels
