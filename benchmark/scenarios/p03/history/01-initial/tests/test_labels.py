from crm.customers import load_customer
from crm.formatting import address_lines
from crm.labels import shipping_label


def test_address_lines_skip_blank_lines():
    assert address_lines({"street": "", "postcode": "D01", "city": "Dublin"}) == ["D01 Dublin"]


def test_shipping_label():
    assert shipping_label(load_customer("c-1", "Ada")) == "Ada\n1 Harbour Road\nD01 Dublin"
