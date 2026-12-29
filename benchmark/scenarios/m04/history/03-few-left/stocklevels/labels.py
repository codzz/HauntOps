def stock_label(level: int) -> str:
    return "in stock" if level > 5 else "few left" if level > 0 else "sold out"
