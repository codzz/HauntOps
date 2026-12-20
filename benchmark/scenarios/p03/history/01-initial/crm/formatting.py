def address_lines(address: dict) -> list[str]:
    lines = [address["street"], f"{address['postcode']} {address['city']}"]
    return [line for line in lines if line.strip()]
