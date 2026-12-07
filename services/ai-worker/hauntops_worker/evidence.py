"""Evidence rows written by agents, and the only approved way to put evidence into a prompt."""

from __future__ import annotations

import json
import uuid
from dataclasses import dataclass, field
from datetime import datetime
from decimal import ROUND_HALF_UP, Decimal
from typing import Any, Literal

import psycopg

from hauntops_worker.db import Origin
from hauntops_worker.safety import redact, truncate, wrap_untrusted

EvidenceType = Literal["Log", "Commit", "SourceFile", "Analyzer", "Reproduction", "Other", "Metric", "Deployment"]


@dataclass(frozen=True)
class EvidenceDraft:
    """Evidence built in memory by a stage and inserted in the same transaction that completes the stage."""

    type: EvidenceType
    provider: str
    title: str
    summary: str
    reliability: float
    origin: Origin
    source_ref: str | None = None
    occurred_at: datetime | None = None
    excerpt: str | None = None
    reliability_notes: str | None = None
    metadata: dict[str, Any] = field(default_factory=dict)
    id: uuid.UUID = field(default_factory=uuid.uuid4)

    def __post_init__(self) -> None:
        if not 0 <= self.reliability <= 1:
            raise ValueError("reliability must be between 0 and 1")


def insert_evidence(
    cur: psycopg.Cursor[Any], *, project_id: uuid.UUID, incident_id: uuid.UUID, investigation_id: uuid.UUID,
    drafts: list[EvidenceDraft],
) -> None:
    for d in drafts:
        cur.execute(
            """
            INSERT INTO evidence (id, project_id, incident_id, investigation_id, type, provider, source_ref, title, summary,
                                  occurred_at, collected_at, excerpt, metadata, reliability, reliability_notes, origin)
            VALUES (%s, %s, %s, %s, %s, %s, %s, %s, %s, %s, now(), %s, %s::jsonb, %s, %s, %s)
            """,
            (
                d.id, project_id, incident_id, investigation_id, d.type, truncate(d.provider, 100),
                None if d.source_ref is None else truncate(d.source_ref, 2000), truncate(redact(d.title), 500),
                redact(d.summary), d.occurred_at, None if d.excerpt is None else redact(d.excerpt), json.dumps(d.metadata),
                Decimal(str(d.reliability)).quantize(Decimal("0.01"), rounding=ROUND_HALF_UP), d.reliability_notes, d.origin,
            ),
        )


def render_for_prompt(evidence_id: str, evidence_type: str, reliability: float, title: str, summary: str, excerpt: str | None) -> str:
    """
    Evidence text comes from logs, repositories and tools, so all of it is untrusted. Only the id, type and
    reliability (values HauntOps produced itself) appear outside the untrusted block.
    """
    body = f"Title: {title}\nSummary: {summary}" + (f"\nExcerpt:\n{excerpt}" if excerpt else "")
    return f"Evidence {evidence_id} (type {evidence_type}, reliability {reliability:.2f}):\n" + wrap_untrusted(f"evidence:{evidence_id}", body)
