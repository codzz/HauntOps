namespace Shipping;

public sealed record Basket(IReadOnlyList<decimal> ItemWeightsKg);

public static class ShippingQuote
{
    public const decimal RatePerKg = 1.20m;
    public const decimal MinimumCharge = 4.00m;

    public static decimal Total(Basket basket) =>
        Math.Max(MinimumCharge, Math.Round(basket.ItemWeightsKg.Sum() * RatePerKg, 2));

    // Shown next to each item in the basket.
    public static decimal PerItem(Basket basket)
    {
        decimal shippingTotal = Total(basket);
        decimal itemCount = basket.ItemWeightsKg.Count;
        return Math.Round(shippingTotal / itemCount, 2);
    }
}
