namespace OrderService.Domain;

public record OrderLine(string Sku, int Quantity);

public record ShippingAddress(string Recipient, string? Street, string? City, string? Country, string Region)
{
    public static ShippingAddress CollectInStore(string recipient) => new(recipient, null, null, null, "store-pickup");
}

public record Order(Guid Id, string CustomerId, IReadOnlyList<OrderLine> Lines, ShippingAddress Shipping);