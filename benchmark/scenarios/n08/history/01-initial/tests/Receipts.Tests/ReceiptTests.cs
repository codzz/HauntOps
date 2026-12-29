using Receipts;
using Xunit;

public class ReceiptTests
{
    private sealed class Service : IPrintService
    {
        public string? Document { get; private set; }
        public void Send(string document) => Document = document;
    }

    [Fact]
    public void The_receipt_shows_the_total()
    {
        var service = new Service();
        new ReceiptPrinter(service).Print("o-1", 12.5m);
        Assert.Equal("Receipt o-1: 12.50", service.Document);
    }

    [Fact]
    public void An_address_needs_an_at_sign() => Assert.Throws<FormatException>(() => EmailCheck.Require("nobody"));
}
