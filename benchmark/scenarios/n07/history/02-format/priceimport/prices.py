def import_prices(rows: list[dict[str, str]], store: dict[str, float]) -> int:
    count = 0
    for row in rows:
        price = float(row["unit_price"])
        store[row["sku"]] = round(price, 2)
        count += 1
    return count
