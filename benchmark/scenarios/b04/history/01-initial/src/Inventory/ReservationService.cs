namespace Inventory;

public sealed class ReservationService(StockLedger ledger)
{
    public int Reserve(string rawSku, int quantity) => ledger.Reserve(SkuInput.Normalise(rawSku), quantity);
}
