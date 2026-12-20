from vendor.isodate_lite import parse


def event_time(payload: dict):
    return parse(payload["occurred_at"])


def event_name(payload: dict) -> str:
    return payload.get("name", "unknown")
