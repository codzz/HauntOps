from datetime import datetime, timezone

from tracking.events import event_time


def test_offset_times():
    assert event_time({"occurred_at": "2026-11-01T10:00:00+01:00"}).hour == 10


def test_utc_times():
    assert event_time({"occurred_at": "2026-11-01T10:00:00Z"}) == datetime(2026, 11, 1, 10, tzinfo=timezone.utc)
