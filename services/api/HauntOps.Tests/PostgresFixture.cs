using System.Net.Http.Json;
using HauntOps.Infrastructure.Persistence;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.EntityFrameworkCore;
using Testcontainers.PostgreSql;

namespace HauntOps.Tests;

/// <summary>Starts a throwaway PostgreSQL container and hosts the real API against it. Requires Docker.</summary>
public sealed class PostgresFixture : WebApplicationFactory<Program>, IAsyncLifetime
{
    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("postgres:17-alpine").Build();

    public async Task InitializeAsync()
    {
        await _postgres.StartAsync();
        _ = Server; // start the API host now so startup migrations have run before any test touches the database
    }

    public new async Task DisposeAsync()
    {
        await base.DisposeAsync();
        await _postgres.DisposeAsync();
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        // Program reads this during startup, so it must be set before the host is built.
        builder.UseSetting("ConnectionStrings:Default", _postgres.GetConnectionString());
        builder.UseSetting("RateLimit:AuthPerMinute", "1000"); // the rate limits themselves are tested separately
        builder.UseSetting("RateLimit:ActionsPerMinute", "1000");
        builder.UseSetting("RateLimit:RecoveryPerMinute", "1000");
        builder.UseSetting("Notifications:SettleSeconds", "0"); // events are written before the tests read them
        builder.UseSetting("HAUNTOPS_ENCRYPTION_KEY", EncryptionKey);
        // Email is configured, but messages go to Email (a recorder); no SMTP server is ever contacted.
        builder.UseSetting("HAUNTOPS_SMTP_HOST", "smtp.example.test");
        builder.UseSetting("HAUNTOPS_SMTP_FROM", "hauntops@example.test");
        builder.UseSetting("HAUNTOPS_PUBLIC_URL", PublicUrl);
        // Outbound integration calls go to a fake handler; tests never contact real providers.
        builder.ConfigureTestServices(s =>
        {
            s.AddHttpClient(HauntOps.Api.Integrations.ConnectionTester.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => Http);
            s.AddHttpClient(HauntOps.Api.Models.ModelConnectionTester.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => Http);
            s.AddSingleton<HauntOps.Api.Email.IEmailSender>(Email);
        });
    }

    public const string PublicUrl = "https://hauntops.example.test";

    public RecordingEmailSender Email { get; } = new();

    /// <summary>Random per test run. Test value only.</summary>
    public static readonly string EncryptionKey = Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));

    public FakeHttpHandler Http { get; } = new();

    /// <summary>Creates a user with a known password directly in the database and returns a client signed in as that user.</summary>
    /// <summary>Password of every user created by the fixture. Test value only.</summary>
    public const string TestPassword = "test-password-123!";

    public async Task<(HttpClient Client, Guid UserId)> CreateSignedInClientAsync(
        string? email = null, bool isAdmin = false, HauntOps.Domain.DataOrigin origin = HauntOps.Domain.DataOrigin.Demo)
    {
        email ??= $"user-{Guid.NewGuid():N}@example.test";
        const string password = TestPassword;
        var user = new HauntOps.Domain.User
        {
            Id = Guid.NewGuid(), Email = email, DisplayName = "Test User", IsAdmin = isAdmin,
            Origin = origin, CreatedAt = DateTimeOffset.UtcNow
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
        var cookie = response.Headers.GetValues("Set-Cookie").First(c => c.StartsWith("hauntops.auth=")).Split(';')[0];
        _sessionCookies.AddOrUpdate(client, cookie);
        return (client, user.Id);
    }

    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<HttpClient, string> _sessionCookies = new();

    /// <summary>The "name=value" session cookie of a client created by CreateSignedInClientAsync.</summary>
    public string SessionCookieFor(HttpClient client) =>
        _sessionCookies.TryGetValue(client, out var cookie) ? cookie : throw new InvalidOperationException("Client was not signed in by the fixture.");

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

/// <summary>Own database: first-run setup depends on no administrator existing yet.</summary>
[CollectionDefinition("setup")]
public class SetupCollection : ICollectionFixture<PostgresFixture>;
