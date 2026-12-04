using OrderService.Domain;
using OrderService.Mapping;

var builder = WebApplication.CreateBuilder(args);
var app = builder.Build();

app.MapPost("/api/orders", (CreateOrderRequest request) =>
{
    var customer = CustomerDirectory.Find(request.CustomerId);
    var order = new Order(Guid.NewGuid(), customer.Id, request.Lines, OrderMapper.ToShippingAddress(customer));
    return Results.Created($"/api/orders/{order.Id}", order);
});

app.Run();

public record CreateOrderRequest(string CustomerId, IReadOnlyList<OrderLine> Lines);