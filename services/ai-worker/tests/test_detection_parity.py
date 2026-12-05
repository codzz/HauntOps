"""
Property 5: the detector's Message_Pattern equals the log investigator's normalisation.

The detector must not keep its own copy of the normalisation rules. `detection.pattern(m)` is
`log_investigator.fingerprint(m)`, which is `truncate(normalise(redact(m)), 300)`: the full raw message is redacted
before it is normalised and cut, so a secret straddling the cut is never kept in part. Checked against the shared vectors in
testdata/detection-vectors.json (also read by the API suite) and against seeded random messages. Pure functions
only: no database, no model, no network.

**Validates: Requirements 3.2, 7.8**
"""

from __future__ import annotations

import inspect
import json
import random
import uuid
from typing import Any

import pytest

from hauntops_worker import detection
from hauntops_worker.agents import log_investigator
from hauntops_worker.safety import redact, truncate

from .conftest import REPO

VECTORS: dict[str, Any] = json.loads((REPO / "testdata" / "detection-vectors.json").read_text(encoding="utf-8"))
FINGERPRINT_VECTORS: list[dict[str, str]] = VECTORS["fingerprint"]
REDACTION_VECTORS: list[dict[str, str]] = VECTORS["redaction"]

SEEDS = (5, 17, 2026)
MESSAGES_PER_SEED = 300


def expected_pattern(message: str) -> str:
    """The rule stated by the design, built only from the shared helpers: redact whole, normalise, then cut."""
    return truncate(log_investigator.normalise(redact(message)), 300)


# ---------------------------------------------------------------------------------------------------------------------
# Shared vectors.
# ---------------------------------------------------------------------------------------------------------------------


def test_vector_file_has_both_sections() -> None:
    assert FINGERPRINT_VECTORS, "testdata/detection-vectors.json has no fingerprint vectors"
    assert REDACTION_VECTORS, "testdata/detection-vectors.json has no redaction vectors"
    names = [v["name"] for v in FINGERPRINT_VECTORS]
    assert len(names) == len(set(names)), "fingerprint vector names must be unique"


@pytest.mark.parametrize("vector", FINGERPRINT_VECTORS, ids=[v["name"] for v in FINGERPRINT_VECTORS])
def test_fingerprint_vectors(vector: dict[str, str]) -> None:
    message = vector["input"]
    assert log_investigator.fingerprint(message) == vector["fingerprint"]
    assert detection.pattern(message) == vector["expected"]
    assert detection.pattern(message) == expected_pattern(message)
    assert len(detection.pattern(message)) <= detection.PATTERN_LIMIT


def test_timeout_example_gives_one_pattern() -> None:
    by_name = {v["name"]: v for v in FINGERPRINT_VECTORS}
    assert by_name["timeout-5000ms"]["input"] == "timeout after 5000ms"
    assert by_name["timeout-37ms"]["input"] == "timeout after 37ms"
    assert by_name["timeout-5000ms"]["expected"] == by_name["timeout-37ms"]["expected"]
    assert detection.pattern("timeout after 5000ms") == detection.pattern("timeout after 37ms")

    rng = random.Random(37)
    patterns = {detection.pattern(f"timeout after {rng.randint(0, 9_999_999)}ms") for _ in range(200)}
    assert patterns == {"timeout after <n>ms"}


@pytest.mark.parametrize("vector", REDACTION_VECTORS, ids=[v["name"] for v in REDACTION_VECTORS])
def test_redaction_vectors(vector: dict[str, str]) -> None:
    """Python half of redaction parity; the API suite checks SecretRedactor against the same vectors."""
    assert redact(vector["input"]) == vector["expected"]


# ---------------------------------------------------------------------------------------------------------------------
# No copy of the normalisation rules.
# ---------------------------------------------------------------------------------------------------------------------


def test_detection_uses_the_log_investigator_fingerprint_itself() -> None:
    assert detection.fingerprint is log_investigator.fingerprint
    assert detection.pattern.__globals__["fingerprint"] is log_investigator.fingerprint
    assert detection.redact is redact
    assert detection.truncate is truncate

    source = inspect.getsource(detection)
    for name in ("_UUID", "_HEX", "_QUOTED", "_NUMBER", "_SPACE"):
        regex = getattr(log_investigator, name).pattern
        assert regex not in source, f"detection.py contains a copy of log_investigator.{name}"


def test_pattern_calls_fingerprint_at_runtime(monkeypatch: pytest.MonkeyPatch) -> None:
    seen: list[str] = []

    def spy(message: str) -> str:
        seen.append(message)
        return "spy-fingerprint"

    monkeypatch.setattr(detection, "fingerprint", spy)
    assert detection.pattern("anything 42") == "spy-fingerprint"
    assert seen == ["anything 42"]


# ---------------------------------------------------------------------------------------------------------------------
# Seeded random messages.
# ---------------------------------------------------------------------------------------------------------------------

_WORDS = ("timeout", "after", "connection", "refused", "order", "user", "not", "found", "retry", "of", "failed",
          "commit", "object", "disk", "full", "on", "upstream", "v2", "sha256", "http2", "payment", "error",
          "Tiempo", "agotado", "\u00e9t\u00e9", "\u2713")
_SPACES = (" ", " ", " ", "  ", "\t", "\n", "\r\n", "\u00a0", "\u3000")
_FAKE_SECRETS = ("token=abc", "password=\"hunter2\"", "Bearer test-token-not-real-0001",
                 "postgres://hauntops:test-password@db:5432/app", "AKIAEXAMPLE000000000",
                 "ghp_notARealTokenJustTestData000000", "api_key: 'test-key-value'")


def _hex(rng: random.Random) -> str:
    return "".join(rng.choice("0123456789abcdefABCDEF") for _ in range(rng.randint(6, 20)))


def _token(rng: random.Random) -> str:
    kind = rng.randrange(10)
    if kind == 0:
        return str(uuid.UUID(int=rng.getrandbits(128)))
    if kind == 1:
        return str(rng.randint(0, 10 ** rng.randint(1, 12)))
    if kind == 2:
        return f"{rng.randint(0, 999)}.{rng.randint(0, 99)}{rng.choice(('s', 'ms', ''))}"
    if kind == 3:
        return _hex(rng)
    if kind == 4:
        return "0x" + _hex(rng)
    if kind == 5:
        inner = " ".join(rng.choice(_WORDS) for _ in range(rng.randint(0, 3)))
        return f"\"{inner}\"" if rng.random() < 0.5 else f"'{inner}'"
    if kind == 6:
        return rng.choice(_FAKE_SECRETS)
    if kind == 7:
        return f"{rng.randint(1, 255)}.{rng.randint(0, 255)}.{rng.randint(0, 255)}.{rng.randint(0, 255)}:{rng.randint(1, 65535)}"
    return rng.choice(_WORDS)


def _message(rng: random.Random) -> str:
    parts = [_token(rng) for _ in range(rng.randint(0, 12))]
    message = "".join(part + rng.choice(_SPACES) for part in parts)
    if rng.random() < 0.15:
        message = message * rng.randint(5, 40)  # longer than the 300-character limit
    if rng.random() < 0.2:
        message = rng.choice(_SPACES) + message
    return message


@pytest.mark.parametrize("seed", SEEDS)
def test_random_messages_match_the_log_investigator(seed: int) -> None:
    rng = random.Random(seed)
    for index in range(MESSAGES_PER_SEED):
        message = _message(rng)
        actual = detection.pattern(message)
        assert actual == expected_pattern(message), f"seed={seed} index={index} message={message!r}"
        assert len(actual) <= detection.PATTERN_LIMIT, f"seed={seed} index={index}"
        # The pattern is stable: computing it again from the same stored message gives the same value.
        assert detection.pattern(message) == actual
