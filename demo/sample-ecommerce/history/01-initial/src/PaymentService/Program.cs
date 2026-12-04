var builder = WebApplication.CreateBuilder(args);
var app = builder.Build();

app.MapPost("/api/payments/authorize", (AuthorizeRequest request) =>
    Results.Ok(new { request.OrderId, Authorized = request.Amount > 0 }));

app.Run();

public record AuthorizeRequest(string OrderId, decimal Amount);