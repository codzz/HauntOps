def check_address(address: str) -> str:
    if "@" not in address:
        raise ValueError("address has no @ sign")
    return address.strip().lower()
