import httpx

from quotes.services import service_url


def fetch_price(sku: str) -> float:
    response = httpx.get(f"{service_url('pricing')}/prices/{sku}", timeout=5)
    response.raise_for_status()
    return float(response.json()["price"])
