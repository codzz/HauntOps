"""
Generates app.jsonl, the SIMULATED demo log fixture for the inventory service (DEMO DATA). Deterministic (fixed seed).

    python demo/inventory-service/logs/generate_logs.py

Story (2026-02-06, UTC): steady reservations from 13:00; inventory-service deploys version 1.7.0 at 14:25; from 14:30
reservations for items without a warehouse fail with KeyError: 'warehouse'.
"""

from __future__ import annotations

import json
import random
from datetime import UTC, datetime, timedelta
from pathlib import Path

OUT = Path(__file__).with_name("app.jsonl")
START = datetime(2026, 2, 6, 13, 0, tzinfo=UTC)
END = datetime(2026, 2, 6, 16, 0, tzinfo=UTC)
DEPLOY = datetime(2026, 2, 6, 14, 25, tzinfo=UTC)
BROKEN_FROM = datetime(2026, 2, 6, 14, 30, tzinfo=UTC)

rng = random.Random(20260206)
records: list[dict[str, object]] = []

TRACEBACK = (
    "Unhandled exception in POST /reservations\n"
    "Traceback (most recent call last):\n"
    '  File "/app/inventory/__main__.py", line 15, in do_POST\n'
    "    result = reserve(STOCK, body)\n"
    '  File "/app/inventory/reservations.py", line 22, in reserve\n'
    '    warehouse = str(item["warehouse"])\n'
    "KeyError: 'warehouse'"
)


def add(ts: datetime, level: str, service: str, message: str, request_id: str | None = None) -> None:
    record: dict[str, object] = {
        "timestamp": ts.isoformat(timespec="milliseconds").replace("+00:00", "Z"),
        "level": level, "service": service, "message": message,
    }
    if request_id:
        record["requestId"] = request_id
    records.append(record)


def main() -> None:
    t, n = START, 0
    while t < END:
        n += 1
        rid = f"inv-{n:05d}"
        at = t + timedelta(milliseconds=rng.randint(0, 800))
        has_warehouse = rng.random() < 0.5
        add(at, "info", "storefront", f"POST /checkout 202 calling inventory-service for sku-{rng.randint(1, 9)}", rid)
        reserve_at = at + timedelta(milliseconds=rng.randint(5, 30))
        if reserve_at >= BROKEN_FROM and not has_warehouse:
            add(reserve_at, "error", "inventory-service", TRACEBACK, rid)
            add(reserve_at + timedelta(milliseconds=2), "error", "storefront", "Reservation failed: inventory-service returned 500", rid)
        else:
            add(reserve_at, "info", "inventory-service", f"Reserved {rng.randint(1, 4)} units from {'north' if has_warehouse else 'main'}", rid)
        t += timedelta(seconds=30)

    add(DEPLOY, "info", "inventory-service", "Deployment started: inventory-service version 1.7.0 (previous 1.6.2)")
    add(DEPLOY + timedelta(minutes=3), "info", "inventory-service", "Deployment completed: inventory-service version 1.7.0")

    records.sort(key=lambda r: (str(r["timestamp"]), str(r["service"]), str(r["message"])))
    with OUT.open("w", encoding="utf-8", newline="\n") as f:
        for i, record in enumerate(records, start=1):
            f.write(json.dumps({"recordId": f"inv-demo-{i:06d}", **record}, separators=(",", ":")) + "\n")
    print(f"Wrote {len(records)} records to {OUT}")


if __name__ == "__main__":
    main()
