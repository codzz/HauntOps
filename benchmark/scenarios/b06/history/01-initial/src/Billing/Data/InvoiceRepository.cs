namespace Billing.Data;

public sealed record Invoice(Guid Id, string Number, decimal Amount);

public interface IInvoiceStore
{
    Task<Invoice?> FindAsync(Guid id, CancellationToken ct);
}

public sealed class InvoiceRepository(IInvoiceStore store)
{
    public async Task<Invoice> GetAsync(Guid id, CancellationToken ct = default) =>
        await store.FindAsync(id, ct) ?? throw new KeyNotFoundException($"Invoice {id} does not exist.");
}
