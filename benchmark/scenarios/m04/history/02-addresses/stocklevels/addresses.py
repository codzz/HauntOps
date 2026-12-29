HOSTS = {"supplier": "supplier.test", "warehouse": "warehouse.test/api"}


def address_of(service: str) -> str:
    return f"https://{HOSTS[service]}/"
