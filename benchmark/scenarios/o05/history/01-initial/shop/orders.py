class OrderNotFound(Exception):
    pass


def find_order(rows: dict[str, dict], order_id: str) -> dict:
    if order_id not in rows:
        raise OrderNotFound(order_id)
    return rows[order_id]
