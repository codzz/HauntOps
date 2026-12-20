"""Small ISO 8601 parser, vendored from an internal utilities package (BENCHMARK DATA). Version 2: no regex, faster."""
from datetime import datetime, timedelta, timezone


def parse(value: str) -> datetime:
    text = value.strip()
    stamp, offset = text[:19], text[19:]
    moment = datetime.strptime(stamp, "%Y-%m-%dT%H:%M:%S")
    if not offset:
        return moment
    if offset[0] not in "+-" or len(offset) != 6:
        raise ValueError(f"invalid UTC offset {offset!r}")
    sign = 1 if offset[0] == "+" else -1
    hours, minutes = int(offset[1:3]), int(offset[4:6])
    return moment.replace(tzinfo=timezone(sign * timedelta(hours=hours, minutes=minutes)))
