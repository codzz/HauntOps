from dataclasses import dataclass

from orderlist.catalog import product_name


@dataclass
class OrderRow:
    id: str
    skus: list[str]


def list_orders(orders: list[OrderRow]) -> list[dict]:
    return [{"id": o.id, "items": len(o.skus), "names": [product_name(sku) for sku in o.skus]} for o in orders]
