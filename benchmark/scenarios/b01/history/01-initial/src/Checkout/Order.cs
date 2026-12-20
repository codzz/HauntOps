namespace Checkout;

public sealed record OrderLine(string Sku, int Quantity, decimal UnitPrice);

public sealed class Order
{
    public required IReadOnlyList<OrderLine> Lines { get; init; }
    public required Currency Currency { get; init; }
}

public static class OrderFactory
{
    public static Order Create(IReadOnlyList<OrderLine> lines, string? currencyCode) =>
        new() { Lines = lines, Currency = Currency.Find(currencyCode) ?? Currency.Euro };
}
