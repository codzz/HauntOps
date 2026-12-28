using Invoices;
using Xunit;

public class InvoiceStoreTests
{
    private sealed class Storage : IObjectStorage
    {
        public List<string> Keys { get; } = [];
        public void Put(string bucket, string key, byte[] content) => Keys.Add($"{bucket}/{key}");
    }

    [Fact]
    public void Uploads_under_the_returned_key()
    {
        var storage = new Storage();
        var key = new InvoiceStore(storage).Upload(17, new DateOnly(2026, 1, 2), [1]);
        Assert.Equal($"invoices/{key}", Assert.Single(storage.Keys));
        Assert.Contains("17", key);
    }
}
