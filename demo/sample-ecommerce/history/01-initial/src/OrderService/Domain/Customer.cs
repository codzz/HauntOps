namespace OrderService.Domain;

public record Address(string Street, string City, string Country);

public record Customer(string Id, string Name, Address? DefaultAddress);

public static class CustomerDirectory
{
    // Stands in for a call to CustomerService.
    public static Customer Find(string id) => new(id, "Customer " + id, null);
}