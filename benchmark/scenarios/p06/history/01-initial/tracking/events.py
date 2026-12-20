from vendor.isodate_lite import parse


def event_time(payload: dict):
    return parse(payload["occurred_at"])
