using HauntOps.Infrastructure;
using HauntOps.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

var connectionString = builder.Configuration.GetConnectionString("Default")
    ?? throw new InvalidOperationException(
        "ConnectionStrings:Default is not configured. Set ConnectionStrings__Default (see .env.example).");

builder.Services.AddInfrastructure(connectionString);
builder.Services.AddProblemDetails();

var app = builder.Build();

// The API owns the schema. Apply migrations at startup, waiting for the database to accept connections.
await ApplyMigrationsAsync(app);

app.UseExceptionHandler();

app.MapGet("/health", async (HauntOpsDbContext db, CancellationToken ct) =>
{
    var databaseUp = await db.Database.CanConnectAsync(ct);
    var body = new { status = databaseUp ? "healthy" : "unhealthy", database = databaseUp ? "up" : "down" };
    return databaseUp ? Results.Ok(body) : Results.Json(body, statusCode: StatusCodes.Status503ServiceUnavailable);
});

app.Run();

static async Task ApplyMigrationsAsync(WebApplication app)
{
    const int maxAttempts = 30;
    for (var attempt = 1; ; attempt++)
    {
        try
        {
            using var scope = app.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<HauntOpsDbContext>();
            await db.Database.MigrateAsync();
            app.Logger.LogInformation("Database migrations applied.");
            return;
        }
        catch (Exception ex) when (attempt < maxAttempts)
        {
            app.Logger.LogWarning("Database not ready (attempt {Attempt}/{Max}): {Message}", attempt, maxAttempts, ex.Message);
            await Task.Delay(TimeSpan.FromSeconds(2));
        }
    }
}

// Exposed so integration tests can host the API.
public partial class Program;
