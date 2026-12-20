from crm.customers import Customer
from crm.formatting import address_lines


def shipping_label(customer: Customer) -> str:
    return "\n".join([customer.name, *address_lines(customer.address)])
