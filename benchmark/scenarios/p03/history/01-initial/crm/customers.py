from dataclasses import dataclass

_ADDRESSES = {"c-1": {"street": "1 Harbour Road", "postcode": "D01", "city": "Dublin"}}


@dataclass
class Customer:
    id: str
    name: str
    address: dict


def load_customer(customer_id: str, name: str) -> Customer:
    return Customer(customer_id, name, _ADDRESSES[customer_id])
