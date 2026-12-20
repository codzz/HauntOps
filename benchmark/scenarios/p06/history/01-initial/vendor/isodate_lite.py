"""Small ISO 8601 parser, vendored from an internal utilities package (BENCHMARK DATA)."""
from datetime import datetime


def parse(value: str) -> datetime:
    text = value.strip()
    if text.endswith("Z"):
        text = text[:-1] + "+00:00"
    return datetime.fromisoformat(text)
