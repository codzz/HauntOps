using OrderService.Domain;
using OrderService.Mapping;
using Xunit;

namespace OrderService.Tests;

public class OrderMapperTests
{
    [Fact]
    public void ToShippingAddress_copies_the_default_address()
    {
        var customer = new Customer("c-1", "Ada", new Address("1 Main St", "Lisbon", "PT"));
        var shipping = OrderMapper.ToShippingAddress(customer);
        Assert.Equal("Lisbon", shipping.City);
        Assert.Equal("PT", shipping.Country);
    }

    [Fact]
    public void ToShippingAddress_falls_back_to_store_pickup_without_a_default_address()
    {
        var customer = new Customer("c-2", "Grace", null);
        var shipping = OrderMapper.ToShippingAddress(customer);
        Assert.Equal("store-pickup", shipping.Region);
    }
}