using Billing.Data;
using Xunit;

public class InvoiceRepositoryTests
{
    private sealed class Store(params Invoice[] invoices) : IInvoiceStore
    {
        public Task<Invoice?> FindAsync(Guid id, CancellationToken ct) => Task.FromResult(invoices.FirstOrDefault(i => i.Id == id));
    }

    [Fact]
    public async Task Existing_invoice_is_returned()
    {
        var invoice = new Invoice(Guid.NewGuid(), "INV-1", 12m);
        Assert.Equal(invoice, await new InvoiceRepository(new Store(invoice)).GetAsync(invoice.Id));
    }

    [Fact]
    public async Task Missing_invoice_is_an_error() =>
        await Assert.ThrowsAsync<KeyNotFoundException>(() => new InvoiceRepository(new Store()).GetAsync(Guid.NewGuid()));

    [Fact]
    public void Connection_string_carries_the_pool_size() =>
        Assert.Contains("Maximum Pool Size=7", new DatabaseOptions("billing", 7, 15).ConnectionString("db"));
}
