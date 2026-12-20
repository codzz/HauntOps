from orderlist.orders import OrderRow, list_orders


def test_lists_orders_with_item_counts():
    rows = list_orders([OrderRow("o-1", ["AB-1", "CD-2"])])
    assert rows[0]["id"] == "o-1" and rows[0]["items"] == 2


def test_lists_product_names():
    assert list_orders([OrderRow("o-1", ["AB-1"])])[0]["names"] == ["Teapot"]
