import httpx


class ProviderError(Exception):
    pass


def charge(amount_cents: int, token: str, base_url: str = "https://pay.example.test") -> str:
    response = httpx.post(f"{base_url}/charges", json={"amount": amount_cents, "token": token}, timeout=10)
    if response.status_code >= 500:
        raise ProviderError(f"payments provider returned HTTP {response.status_code}")
    response.raise_for_status()
    return response.json()["id"]
