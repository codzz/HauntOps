"""
Fallback between models: the project's or installation's model first, then the administrator's fallbacks in order.
A model is skipped when it raises ModelUnavailable (no key, unreachable, an HTTP error) or fails unexpectedly;
the reasons are kept so the investigation says which models were tried. Prices turn the answer's token counts into a
cost.
"""

from __future__ import annotations

import logging
from dataclasses import dataclass
from decimal import Decimal

from hauntops_worker.models.provider import ModelProvider, ModelRequest, ModelResult, ModelUnavailable

MAX_REASON = 300
log = logging.getLogger("hauntops.worker")


def cost_of(input_tokens: int | None, output_tokens: int | None, input_price: Decimal | None,
            output_price: Decimal | None) -> float | None:
    """Tokens times the price per million tokens, rounded to 6 places; None when any of the four is unknown."""
    if input_tokens is None or output_tokens is None or input_price is None or output_price is None:
        return None
    total = (Decimal(input_tokens) * input_price + Decimal(output_tokens) * output_price) / Decimal(1_000_000)
    return float(round(total, 6))


@dataclass(frozen=True)
class Entry:
    label: str  # shown in attempts: "installation model" or the profile's name
    provider: ModelProvider
    # The same model and key is tried once: "installation" or the profile's id (a profile used as the project's model
    # and as a fallback). Two profiles for the same model on different accounts are both tried.
    identity: str | None
    input_price: Decimal | None
    output_price: Decimal | None
    profile_name: str | None


class FallbackProvider:
    def __init__(self, entries: list[Entry]) -> None:
        if not entries:
            raise ValueError("FallbackProvider needs at least one model.")
        seen: set[str] = set()
        self.entries: list[Entry] = []
        for e in entries:
            if e.identity is not None:
                if e.identity in seen:
                    continue
                seen.add(e.identity)
            self.entries.append(e)

    def complete(self, request: ModelRequest) -> ModelResult:
        attempts: list[dict[str, str]] = []
        for e in self.entries:
            try:
                result = e.provider.complete(request)
            except ModelUnavailable as ex:
                attempts.append({"label": e.label, "error": str(ex)[:MAX_REASON]})
                continue
            except Exception as ex:  # noqa: BLE001 - an adapter bug in one model must not cancel the rest of the chain
                log.exception("Model %r failed unexpectedly; trying the next one.", e.label)
                attempts.append({"label": e.label, "error": f"Unexpected error ({type(ex).__name__})."})
                continue
            return result.model_copy(update={
                "attempts": attempts, "profile_name": e.profile_name,
                "cost": cost_of(result.input_tokens, result.output_tokens, e.input_price, e.output_price),
            })
        if len(attempts) == 1:
            raise ModelUnavailable(attempts[0]["error"])
        raise ModelUnavailable("No model could answer. " + " ".join(f"{a['label']}: {a['error']}" for a in attempts))
