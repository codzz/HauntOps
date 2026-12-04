"""Stock reservations. Items without a warehouse are served from the main warehouse."""

from __future__ import annotations

from dataclasses import dataclass

DEFAULT_WAREHOUSE = "main"


class OutOfStock(Exception):
    pass


@dataclass(frozen=True)
class Reservation:
    sku: str
    quantity: int
    warehouse: str


def reserve(stock: dict[str, dict[str, int]], item: dict[str, object]) -> Reservation:
    warehouse = str(item.get("warehouse", DEFAULT_WAREHOUSE))
    sku = str(item["sku"])
    quantity = int(item["quantity"])  # type: ignore[arg-type]
    available = stock.get(warehouse, {}).get(sku, 0)
    if available < quantity:
        raise OutOfStock(f"{sku}: {available} available in {warehouse}, {quantity} requested")
    stock[warehouse][sku] = available - quantity
    return Reservation(sku, quantity, warehouse)