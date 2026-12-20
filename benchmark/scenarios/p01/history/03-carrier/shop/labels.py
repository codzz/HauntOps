def carrier_for(warehouse: str) -> str:
    return {"WH-DUB": "AnPost", "WH-FRA": "DHL"}.get(warehouse, "Standard post")
