from dataclasses import dataclass, field

_ADDRESSES = {"c-1": {"street": "1 Harbour Road", "postcode": "D01", "city": "Dublin"}}


@dataclass
class Customer:
    id: str
    name: str
    address: dict | None = field(default=None)

    def fetch_address(self) -> dict:
        if self.address is None:
            self.address = _ADDRESSES[self.id]
        return self.address


def load_customer(customer_id: str, name: str) -> Customer:
    # Addresses are loaded on first use; most requests never need them.
    return Customer(customer_id, name)
