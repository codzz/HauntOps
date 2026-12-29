def import_prices(rows, store):
    count = 0
    for row in rows:
        store[row["sku"]] = round(float(row["unit_price"]), 2)
        count += 1
    return count
