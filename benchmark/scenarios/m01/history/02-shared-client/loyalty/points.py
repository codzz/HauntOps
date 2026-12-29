from loyalty.http import CLIENT


class LoyaltyError(Exception):
    pass


def points_for(base_url: str, token: str, customer: str) -> int:
    response = CLIENT.get(f"{base_url}/points/{customer}")
    if response.status_code != 200:
        raise LoyaltyError(f"loyalty service answered {response.status_code} {response.reason_phrase}")
    return int(response.json()["points"])
