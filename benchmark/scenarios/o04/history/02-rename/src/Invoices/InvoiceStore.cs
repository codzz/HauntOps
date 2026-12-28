namespace Invoices;

public interface IObjectStorage
{
    void Put(string bucket, string key, byte[] content);
}

public sealed class InvoiceStore(IObjectStorage storage)
{
    public static string KeyFor(int number, DateOnly date) => $"{date:yyyy-MM}/invoice-{date:yyyyMMdd}-{number}.pdf";

    public string Upload(int number, DateOnly date, byte[] pdf)
    {
        var key = KeyFor(number, date);
        storage.Put("invoices", key, pdf);
        return key;
    }
}
