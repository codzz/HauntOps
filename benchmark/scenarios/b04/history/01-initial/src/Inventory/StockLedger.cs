namespace Inventory;

public sealed class StockLedger(IDictionary<string, int> onHand)
{
    private readonly Dictionary<string, int> _onHand = new(onHand);

    public int Reserve(string sku, int quantity)
    {
        var available = _onHand[sku];
        if (available < quantity) throw new InvalidOperationException($"Only {available} left.");
        _onHand[sku] = available - quantity;
        return _onHand[sku];
    }
}
