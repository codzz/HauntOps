ADDRESSES = {
    "supplier": "https://supplier.test/api/v2/",
    "warehouse": "https://warehouse.test/api/",
}


def address_of(service: str) -> str:
    return ADDRESSES[service]
