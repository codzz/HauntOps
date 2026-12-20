from dataclasses import dataclass


@dataclass
class OrderRow:
    id: str
    skus: list[str]


def list_orders(orders: list[OrderRow]) -> list[dict]:
    return [{"id": o.id, "items": len(o.skus)} for o in orders]
