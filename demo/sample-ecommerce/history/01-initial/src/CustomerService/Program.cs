var builder = WebApplication.CreateBuilder(args);
var app = builder.Build();

// Customers who only shop in store have no default address on file.
app.MapGet("/api/customers/{id}", (string id) =>
    Results.Ok(new { Id = id, Name = "Customer " + id, DefaultAddress = (object?)null }));

app.Run();