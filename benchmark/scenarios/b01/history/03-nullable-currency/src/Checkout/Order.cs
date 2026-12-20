namespace Checkout;

public sealed record OrderLine(string Sku, int Quantity, decimal UnitPrice);

public sealed class Order
{
    public required IReadOnlyList<OrderLine> Lines { get; init; }

    // Null until the customer picks a currency at the payment step.
    public Currency? Currency { get; init; }
}

public static class OrderFactory
{
    public static Order Create(IReadOnlyList<OrderLine> lines, string? currencyCode) =>
        new() { Lines = lines, Currency = Currency.Find(currencyCode) };
}
