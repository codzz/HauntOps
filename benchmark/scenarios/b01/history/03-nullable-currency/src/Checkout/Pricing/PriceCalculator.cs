namespace Checkout.Pricing;

public static class PriceCalculator
{
    public static decimal Total(Order order)
    {
        var sum = order.Lines.Sum(l => l.UnitPrice * l.Quantity);
        var currency = order.Currency!;
        return Math.Round(sum, currency.MinorUnits, MidpointRounding.ToEven);
    }
}
