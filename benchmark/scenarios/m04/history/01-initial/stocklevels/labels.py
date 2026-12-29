def stock_label(level: int) -> str:
    return "in stock" if level > 0 else "sold out"
