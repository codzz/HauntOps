using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;

namespace HauntOps.Tests;

/// <summary>First-run setup. Runs against its own database, because setup closes once any administrator exists.</summary>
[Collection("setup")]
public class SetupTests(PostgresFixture fixture)
{
    private const string Token = "test-setup-token-not-a-real-secret";

    private static object Body(string token, string email = "first.admin@example.test", string password = "admin-password-12345") =>
        new { token, email, displayName = "First Admin", password };

    [Fact]
    public async Task Setup_creates_exactly_one_first_admin_with_the_right_token_and_then_closes()
    {
        // Without a configured token (or with the .env placeholder) setup is disabled.
        var disabled = fixture.CreateClient();
        Assert.Equal("disabled", (await disabled.GetFromJsonAsync<JsonElement>("/api/v1/setup/status")).GetProperty("status").GetString());
        Assert.Equal(HttpStatusCode.Forbidden, (await disabled.PostAsJsonAsync("/api/v1/setup", Body(Token))).StatusCode);
        using (var placeholder = fixture.WithWebHostBuilder(b => b.UseSetting("HAUNTOPS_SETUP_TOKEN", "CHANGE_ME_generate_a_long_random_setup_token")))
        {
            var c = placeholder.CreateClient();
            Assert.Equal("disabled", (await c.GetFromJsonAsync<JsonElement>("/api/v1/setup/status")).GetProperty("status").GetString());
            Assert.Equal(HttpStatusCode.Forbidden, (await c.PostAsJsonAsync("/api/v1/setup", Body("CHANGE_ME_generate_a_long_random_setup_token"))).StatusCode);
        }

        using var configured = fixture.WithWebHostBuilder(b => b.UseSetting("HAUNTOPS_SETUP_TOKEN", Token));
        var client = configured.CreateClient();
        Assert.Equal("open", (await client.GetFromJsonAsync<JsonElement>("/api/v1/setup/status")).GetProperty("status").GetString());

        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync("/api/v1/setup", Body("wrong-token"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/v1/setup", Body(Token, password: "short"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/v1/setup", Body(Token, email: "not-an-email"))).StatusCode);

        // Several concurrent requests with the right token: exactly one admin is created.
        var attempts = await Task.WhenAll(Enumerable.Range(0, 5).Select(i =>
            configured.CreateClient().PostAsJsonAsync("/api/v1/setup", Body(Token, email: $"admin{i}@example.test"))));
        Assert.Single(attempts, r => r.StatusCode == HttpStatusCode.OK);
        Assert.All(attempts.Where(r => r.StatusCode != HttpStatusCode.OK), r => Assert.Equal(HttpStatusCode.Conflict, r.StatusCode));

        await using (var db = fixture.CreateDbContext())
        {
            var admins = await db.Users.Where(u => u.IsAdmin).ToListAsync();
            var admin = Assert.Single(admins);
            Assert.Equal(HauntOps.Domain.DataOrigin.Live, admin.Origin);
            Assert.DoesNotContain("admin-password-12345", admin.PasswordHash);
        }

        // The successful request signed the new admin in.
        var winner = attempts.Single(r => r.StatusCode == HttpStatusCode.OK);
        Assert.Contains(winner.Headers.GetValues("Set-Cookie"), c => c.StartsWith("hauntops.auth="));
        Assert.True((await winner.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("isAdmin").GetBoolean());

        Assert.Equal("complete", (await client.GetFromJsonAsync<JsonElement>("/api/v1/setup/status")).GetProperty("status").GetString());
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync("/api/v1/setup", Body(Token, email: "late@example.test"))).StatusCode);
    }
}
