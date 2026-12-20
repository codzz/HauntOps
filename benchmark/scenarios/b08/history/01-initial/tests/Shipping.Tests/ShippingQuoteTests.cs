using Shipping;
using Xunit;

public class ShippingQuoteTests
{
    [Fact]
    public void Heavy_baskets_pay_by_weight() => Assert.Equal(12.00m, ShippingQuote.Total(new Basket([4m, 6m])));

    [Fact]
    public void Light_baskets_pay_the_minimum() => Assert.Equal(4.00m, ShippingQuote.Total(new Basket([0.5m])));

    [Fact]
    public void An_empty_basket_still_gets_a_quote() => Assert.Equal(4.00m, ShippingQuote.Total(new Basket([])));
}
