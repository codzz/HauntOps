using OrderService.Domain;

namespace OrderService.Mapping;

public static class OrderMapper
{
    public static ShippingAddress ToShippingAddress(Customer customer)
    {
        var region = ShippingRegions.ForCountry(customer.DefaultAddress!.Country);

        if (customer.DefaultAddress is null)
            return ShippingAddress.CollectInStore(customer.Name);

        var address = customer.DefaultAddress;
        return new ShippingAddress(customer.Name, address.Street, address.City, address.Country, region);
    }
}