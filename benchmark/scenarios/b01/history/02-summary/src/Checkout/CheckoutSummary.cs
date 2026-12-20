namespace Checkout;

public sealed record CheckoutSummary(int LineCount, int ItemCount)
{
    public static CheckoutSummary For(Order order) =>
        new(order.Lines.Count, order.Lines.Sum(l => l.Quantity));
}
