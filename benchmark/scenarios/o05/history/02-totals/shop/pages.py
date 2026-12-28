def order_page(order: dict) -> dict:
    return {"id": order["id"], "lines": len(order["lines"]), "total": order.get("total", 0)}
