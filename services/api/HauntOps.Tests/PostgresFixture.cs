using System.Net.Http.Json;
using HauntOps.Infrastructure.Persistence;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Testcontainers.PostgreSql;

namespace HauntOps.Tests;

/// <summary>Starts a throwaway PostgreSQL container and hosts the real API against it. Requires Docker.</summary>
public sealed class PostgresFixture : WebApplicationFactory<Program>, IAsyncLifetime
{
    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder()
        .WithImage("postgres:17-alpine")
        .Build();

    public async Task InitializeAsync() => await _postgres.StartAsync();

    public new async Task DisposeAsync()
    {
        await base.DisposeAsync();
        await _postgres.DisposeAsync();
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        // Program reads this during startup, so it must be set before the host is built.
        builder.UseSetting("ConnectionStrings:Default", _postgres.GetConnectionString());
        builder.UseSetting("RateLimit:AuthPerMinute", "1000"); // the rate limit itself is tested separately
    }

    /// <summary>Creates a user with a known password directly in the database and returns a client signed in as that user.</summary>
    public async Task<(HttpClient Client, Guid UserId)> CreateSignedInClientAsync(string? email = null)
    {
        email ??= $"user-{Guid.NewGuid():N}@example.test";
        const string password = "test-password-123!";
        var user = new HauntOps.Domain.User
        {
            Id = Guid.NewGuid(), Email = email, DisplayName = "Test User",
            Origin = HauntOps.Domain.DataOrigin.Demo, CreatedAt = DateTimeOffset.UtcNow
        };
        user.PasswordHash = new Microsoft.AspNetCore.Identity.PasswordHasher<HauntOps.Domain.User>().HashPassword(user, password);
        await using (var db = CreateDbContext())
        {
            db.Users.Add(user);
            await db.SaveChangesAsync();
        }
        var client = CreateClient();
        var response = await client.PostAsJsonAsync("/api/v1/auth/login", new { email, password });
        response.EnsureSuccessStatusCode();
        return (client, user.Id);
    }

    public HauntOpsDbContext CreateDbContext()
    {
        var options = new DbContextOptionsBuilder<HauntOpsDbContext>()
            .UseNpgsql(_postgres.GetConnectionString())
            .UseSnakeCaseNamingConvention()
            .Options;
        return new HauntOpsDbContext(options);
    }
}

[CollectionDefinition("postgres")]
public class PostgresCollection : ICollectionFixture<PostgresFixture>;
