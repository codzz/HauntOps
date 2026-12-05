"""Log detector: incidents opened automatically from stored log records (source auto:logs)."""
from __future__ import annotations

import json
import uuid
from typing import Any

import jsonschema
import pytest
from pydantic import ValidationError

from hauntops_worker.contracts.generated.detection_created_event_schema import (
    DetectionCreatedEventPayload,
)
from hauntops_worker.contracts.generated.detection_linked_event_schema import (
    DetectionLinkedEventPayload,
)

from .conftest import CONTRACTS

# ---------------------------------------------------------------------------------------------------
# Contract: payloads of incident.created and incident.detection_linked written by the detector.
# ---------------------------------------------------------------------------------------------------

CREATED_SCHEMA = json.loads((CONTRACTS / "detection-created-event.schema.json").read_text(encoding="utf-8"))
LINKED_SCHEMA = json.loads((CONTRACTS / "detection-linked-event.schema.json").read_text(encoding="utf-8"))

_WINDOW = {"start": "2026-02-06T14:00:00Z", "end": "2026-02-06T14:05:00Z", "minutes": 5}


def created_sample() -> dict[str, Any]:
    return {"source": "auto:logs", "detectionRecordId": str(uuid.uuid4()), "recordCount": 12,
            "window": dict(_WINDOW), "lookBack": False, "messagePattern": "timeout after <n>ms"}


def linked_sample() -> dict[str, Any]:
    return {"detectionRecordId": str(uuid.uuid4()), "recordCount": 12, "window": dict(_WINDOW),
            "outcome": "LinkedOpen", "messagePattern": "timeout after <n>ms"}


CONTRACT_CASES = [
    pytest.param(CREATED_SCHEMA, created_sample, DetectionCreatedEventPayload, id="created"),
    pytest.param(LINKED_SCHEMA, linked_sample, DetectionLinkedEventPayload, id="linked"),
]


def _validator(schema: dict[str, Any]) -> jsonschema.Draft202012Validator:
    return jsonschema.Draft202012Validator(schema, format_checker=jsonschema.Draft202012Validator.FORMAT_CHECKER)


@pytest.mark.parametrize(("schema", "sample", "model"), CONTRACT_CASES)
def test_sample_payload_validates_and_parses(schema: dict[str, Any], sample: Any, model: Any) -> None:
    payload = sample()
    _validator(schema).validate(payload)
    parsed = model.model_validate(payload)
    assert str(parsed.detectionRecordId) == payload["detectionRecordId"]
    assert parsed.model_dump(mode="json")["messagePattern"] == payload["messagePattern"]


@pytest.mark.parametrize(("schema", "sample", "model"), CONTRACT_CASES)
def test_payload_with_extra_message_field_is_rejected(schema: dict[str, Any], sample: Any, model: Any) -> None:
    payload = sample() | {"message": "raw log message text"}
    assert not _validator(schema).is_valid(payload)
    with pytest.raises(ValidationError):
        model.model_validate(payload)


@pytest.mark.parametrize(("schema", "sample", "model"), CONTRACT_CASES)
def test_payload_without_detection_record_id_is_rejected(schema: dict[str, Any], sample: Any, model: Any) -> None:
    payload = sample()
    del payload["detectionRecordId"]
    assert not _validator(schema).is_valid(payload)
    with pytest.raises(ValidationError):
        model.model_validate(payload)
