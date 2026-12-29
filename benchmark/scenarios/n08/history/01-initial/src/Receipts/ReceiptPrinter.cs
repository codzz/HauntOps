namespace Receipts;

public interface IPrintService
{
    void Send(string document);
}

public sealed class ReceiptPrinter(IPrintService service)
{
    public void Print(string order, decimal total) =>
        service.Send($"Receipt {order}: {total.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)}");
}
