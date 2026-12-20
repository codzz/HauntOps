using Checkout;
using Checkout.Pricing;
using Xunit;

public class PriceCalculatorTests
{
    private static readonly OrderLine[] Lines = [new("TEA-1", 2, 4.505m), new("CUP-2", 1, 16.09m)];

    [Fact]
    public void Total_is_rounded_to_the_currency()
    {
        Assert.Equal(25.10m, PriceCalculator.Total(OrderFactory.Create(Lines, "EUR")));
        Assert.Equal(25m, PriceCalculator.Total(OrderFactory.Create(Lines, "jpy")));
    }

    [Fact]
    public void An_order_without_a_currency_is_priced_in_euro()
    {
        Assert.Equal(25.10m, PriceCalculator.Total(OrderFactory.Create(Lines, null)));
    }
}
