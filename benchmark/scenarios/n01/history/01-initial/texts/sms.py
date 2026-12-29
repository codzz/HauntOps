import httpx


class SmsError(Exception):
    pass


def send_sms(base_url: str, token: str, number: str, text: str) -> str:
    response = httpx.post(f"{base_url}/messages", json={"to": number, "text": text}, headers={"X-Token": token}, timeout=10)
    if response.status_code != 201:
        raise SmsError(f"SMS provider answered {response.status_code} {response.reason_phrase}: {response.json()['error']}")
    return response.json()["id"]
