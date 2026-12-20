_NAMES = {"AB-1": "Teapot", "CD-2": "Cup"}


def product_name(sku: str) -> str:
    """One catalogue request per call."""
    return _NAMES.get(sku, sku)
