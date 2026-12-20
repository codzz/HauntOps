from shop.settings import SETTINGS


def pick_warehouse(order_country: str) -> str:
    region = SETTINGS["region"]
    if order_country in ("DE", "AT", "CH"):
        region = "eu-central"
    return SETTINGS["warehouses"][region]
