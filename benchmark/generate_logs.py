"""
Generates the log fixture (logs/app.jsonl) for every benchmark scenario from the "logs" section of its scenario.json.

All records are invented BENCHMARK DATA: no real system, company or person. Output is deterministic (each scenario has
its own seed), so the committed files can be regenerated and reviewed:

    python benchmark/generate_logs.py            # every scenario
    python benchmark/generate_logs.py B01 P03    # selected scenarios
    python benchmark/generate_logs.py --check    # fail if a committed file differs from what the spec produces

The "logs" section of scenario.json:

    seed       integer seed for this scenario
    start/end  the window covered by the records (ISO 8601, UTC)
    traffic    steady requests: {service, method, route, perMinute, status?, durationMs?: [lo, hi]}
    failures   requests on a route that go wrong inside a time range:
               {service, method, route, from, to?, share, status?, durationMs?, level?, message?}
               share is the fraction of that route's requests affected. message, when present, is logged as a separate
               record before the access line (an exception with its stack trace, or a warning).
    events     single records, optionally repeated: {at, service, level, message, every?: minutes, until?}

A route with failures keeps its normal traffic; affected requests replace their normal record.
"""

from __future__ import annotations

import argparse
import json
import random
import sys
from datetime import UTC, datetime, timedelta
from pathlib import Path

ROOT = Path(__file__).resolve().parent / "scenarios"


def _at(value: str) -> datetime:
    return datetime.fromisoformat(value.replace("Z", "+00:00")).astimezone(UTC)


def _ts(dt: datetime) -> str:
    return dt.isoformat(timespec="milliseconds").replace("+00:00", "Z")


def _record(ts: datetime, level: str, service: str, message: str, request_id: str | None = None,
            trace_id: str | None = None, attributes: dict[str, object] | None = None) -> dict[str, object]:
    record: dict[str, object] = {"timestamp": _ts(ts), "level": level, "service": service, "message": message}
    if request_id:
        record["requestId"] = request_id
    if trace_id:
        record["traceId"] = trace_id
    if attributes:
        record["attributes"] = attributes
    return record


def generate(spec: dict[str, object]) -> list[dict[str, object]]:
    rng = random.Random(int(spec["seed"]))  # type: ignore[arg-type]
    start, end = _at(str(spec["start"])), _at(str(spec["end"]))
    failures = [dict(f) for f in spec.get("failures", [])]  # type: ignore[union-attr]
    records: list[dict[str, object]] = []
    counter = 0

    minute = start
    while minute < end:
        for route in spec.get("traffic", []):  # type: ignore[union-attr]
            for _ in range(int(route["perMinute"])):
                counter += 1
                t = minute + timedelta(milliseconds=rng.randint(0, 59_999))
                rid, trace = f"req-{counter:06d}", f"{rng.getrandbits(64):016x}"
                service, method, path = route["service"], route["method"], route["route"]
                failure = next((f for f in failures if f["service"] == service and f["route"] == path
                                and _at(f["from"]) <= t < (_at(f["to"]) if f.get("to") else end)), None)
                if failure and rng.random() < float(failure["share"]):
                    lo, hi = failure.get("durationMs", [15, 60])
                    ms = rng.randint(int(lo), int(hi))
                    status = int(failure.get("status", 500))
                    if failure.get("message"):
                        records.append(_record(t, failure.get("level", "error"), service, failure["message"], rid, trace))
                    level = "error" if status >= 500 else "warn" if status >= 400 or ms >= 1000 else "info"
                    records.append(_record(t + timedelta(milliseconds=ms), level, service, f"{method} {path} {status} {ms}ms",
                                           rid, trace, {"http.method": method, "http.route": path,
                                                        "http.status_code": status, "duration_ms": ms}))
                    continue
                lo, hi = route.get("durationMs", [8, 60])
                ms = rng.randint(int(lo), int(hi))
                status = int(route.get("status", 200))
                records.append(_record(t + timedelta(milliseconds=ms), "info", service, f"{method} {path} {status} {ms}ms",
                                       rid, trace, {"http.method": method, "http.route": path,
                                                    "http.status_code": status, "duration_ms": ms}))
        minute += timedelta(minutes=1)

    for event in spec.get("events", []):  # type: ignore[union-attr]
        t = _at(event["at"])
        until = _at(event["until"]) if event.get("until") else t
        step = timedelta(minutes=int(event.get("every", 0))) if event.get("every") else None
        while t <= until and t < end:
            records.append(_record(t, event["level"], event["service"], event["message"]))
            if step is None:
                break
            t += step

    records.sort(key=lambda r: (str(r["timestamp"]), str(r["service"]), str(r["message"])))
    return records


def render(records: list[dict[str, object]]) -> str:
    return "".join(json.dumps(r, ensure_ascii=False, separators=(",", ":")) + "\n" for r in records)


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("ids", nargs="*")
    parser.add_argument("--check", action="store_true")
    args = parser.parse_args()
    stale = []
    for scenario in sorted(p for p in ROOT.iterdir() if (p / "scenario.json").is_file()):
        if args.ids and scenario.name not in args.ids:
            continue
        spec = json.loads((scenario / "scenario.json").read_text(encoding="utf-8"))["logs"]
        text = render(generate(spec))
        out = scenario / "logs" / "app.jsonl"
        if args.check:
            if not out.is_file() or out.read_text(encoding="utf-8") != text:
                stale.append(scenario.name)
            continue
        out.parent.mkdir(parents=True, exist_ok=True)
        out.write_bytes(text.encode("utf-8"))
        print(f"{scenario.name}: {text.count(chr(10))} records")
    if stale:
        print("Stale log fixtures: " + ", ".join(stale) + ". Run python benchmark/generate_logs.py", file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main())
