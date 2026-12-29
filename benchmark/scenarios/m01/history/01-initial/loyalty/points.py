import httpx


class LoyaltyError(Exception):
    pass


def points_for(base_url: str, token: str, customer: str) -> int:
    with httpx.Client(headers={"Authorization": f"Bearer {token}"}, timeout=5) as client:
        response = client.get(f"{base_url}/points/{customer}")
    if response.status_code != 200:
        raise LoyaltyError(f"loyalty service answered {response.status_code} {response.reason_phrase}")
    return int(response.json()["points"])
