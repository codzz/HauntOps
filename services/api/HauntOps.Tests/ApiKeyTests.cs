using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using HauntOps.Domain;
using Microsoft.EntityFrameworkCore;

namespace HauntOps.Tests;

/// <summary>
/// Personal API keys: created in a signed-in session, shown once, stored as a hash, and used as "Authorization: Bearer
/// hok_…" with the owner's project access. Read keys only read; no key reaches account, admin or sign-in routes.
/// </summary>
[Collection("postgres")]
public class ApiKeyTests(PostgresFixture fixture)
{
    private static async Task<JsonElement> Ok(HttpResponseMessage r)
    {
        Assert.True(r.IsSuccessStatusCode, $"{(int)r.StatusCode}: {await r.Content.ReadAsStringAsync()}");
        return await r.Content.ReadFromJsonAsync<JsonElement>();
    }

    private async Task<(HttpClient Session, Guid UserId)> UserAsync(bool admin = false) =>
        await fixture.CreateSignedInClientAsync(null, admin, DataOrigin.Live);

    private static async Task<(string Id, string Token)> CreateKeyAsync(HttpClient session, string scope = "read", int? expiresInDays = null)
    {
        var body = await Ok(await session.PostAsJsonAsync("/api/v1/account/api-keys", new { name = "script", scope, expiresInDays }));
        return (body.GetProperty("key").GetProperty("id").GetString()!, body.GetProperty("token").GetString()!);
    }

    private HttpClient KeyClient(string token)
    {
        var client = fixture.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    private static async Task<string> ProjectAsync(HttpClient session) =>
        (await Ok(await session.PostAsJsonAsync("/api/v1/projects", new { name = "Key project" }))).GetProperty("id").GetString()!;

    [Fact]
    public async Task A_key_is_shown_once_stored_as_a_hash_and_listed_without_its_secret()
    {
        var (session, userId) = await UserAsync();
        var (id, token) = await CreateKeyAsync(session);
        Assert.StartsWith("hok_", token);
        Assert.True(token.Length >= 40);

        var list = await Ok(await session.GetAsync("/api/v1/account/api-keys"));
        var row = list.EnumerateArray().Single();
        Assert.Equal(id, row.GetProperty("id").GetString());
        Assert.Equal(token[4..12], row.GetProperty("prefix").GetString());
        Assert.Equal("read", row.GetProperty("scope").GetString());
        Assert.DoesNotContain(token, list.GetRawText());

        await using var db = fixture.CreateDbContext();
        var stored = await db.ApiKeys.SingleAsync(k => k.UserId == userId);
        Assert.NotEqual(token, stored.TokenHash);
        Assert.Equal(64, stored.TokenHash.Length);
        Assert.True(await db.AuditEvents.AnyAsync(a => a.Action == "api_key.created" && a.ActorId == userId));
    }

    [Fact]
    public async Task A_key_acts_as_its_owner_with_the_owners_projects_only()
    {
        var (session, userId) = await UserAsync();
        var mine = await ProjectAsync(session);
        var (other, _) = await UserAsync();
        var theirs = await ProjectAsync(other);
        var (_, token) = await CreateKeyAsync(session);
        var key = KeyClient(token);

        var me = await Ok(await key.GetAsync("/api/v1/auth/me"));
        Assert.Equal(userId.ToString(), me.GetProperty("id").GetString());
        var projects = (await Ok(await key.GetAsync("/api/v1/projects"))).GetRawText();
        Assert.Contains(mine, projects);
        Assert.DoesNotContain(theirs, projects);
        Assert.Equal(HttpStatusCode.NotFound, (await key.GetAsync($"/api/v1/projects/{theirs}")).StatusCode);

        await using var db = fixture.CreateDbContext();
        Assert.NotNull((await db.ApiKeys.SingleAsync(k => k.UserId == userId)).LastUsedAt);
    }

    [Fact]
    public async Task A_read_key_only_reads_and_a_write_key_writes()
    {
        var (session, _) = await UserAsync();
        var project = await ProjectAsync(session);
        var incident = new { projectId = project, title = "From a script", description = "Created with an API key (test data).", severity = "Low" };

        var (_, readToken) = await CreateKeyAsync(session, "read");
        var read = await KeyClient(readToken).PostAsJsonAsync("/api/v1/incidents", incident);
        Assert.Equal(HttpStatusCode.Forbidden, read.StatusCode);

        var (_, writeToken) = await CreateKeyAsync(session, "write");
        Assert.Equal(HttpStatusCode.Created, (await KeyClient(writeToken).PostAsJsonAsync("/api/v1/incidents", incident)).StatusCode);
    }

    [Theory]
    [InlineData("GET", "/api/v1/account/api-keys")]
    [InlineData("POST", "/api/v1/account/api-keys")]
    [InlineData("GET", "/api/v1/admin/audit")]
    [InlineData("GET", "/api/v1/admin/audit/")]
    [InlineData("POST", "/api/v1/auth/password")]
    [InlineData("POST", "/api/v1/auth/logout")]
    [InlineData("GET", "/api/v1/users")]
    [InlineData("POST", "/api/v1/users")]
    [InlineData("GET", "/API/V1/Users/")]
    [InlineData("POST", "/api/v1/users/invitations")]
    [InlineData("POST", "/api/hubs/investigations/negotiate")]
    public async Task No_key_reaches_account_admin_or_sign_in_routes(string method, string path)
    {
        var (session, _) = await UserAsync(admin: true);
        var (_, token) = await CreateKeyAsync(session, "write");
        var response = await KeyClient(token).SendAsync(new HttpRequestMessage(new HttpMethod(method), path) { Content = JsonContent.Create(new { }) });
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Revoked_expired_unknown_and_disabled_owners_keys_are_refused()
    {
        var (session, userId) = await UserAsync();
        var (revokedId, revoked) = await CreateKeyAsync(session);
        Assert.Equal(HttpStatusCode.NoContent, (await session.DeleteAsync($"/api/v1/account/api-keys/{revokedId}")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await KeyClient(revoked).GetAsync("/api/v1/projects")).StatusCode);

        var (expiredId, expired) = await CreateKeyAsync(session, expiresInDays: 1);
        await using (var db = fixture.CreateDbContext())
        {
            var k = await db.ApiKeys.SingleAsync(x => x.Id == Guid.Parse(expiredId));
            k.ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(-1);
            await db.SaveChangesAsync();
        }
        Assert.Equal(HttpStatusCode.Unauthorized, (await KeyClient(expired).GetAsync("/api/v1/projects")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await KeyClient("hok_" + new string('A', 43)).GetAsync("/api/v1/projects")).StatusCode);

        var (_, live) = await CreateKeyAsync(session);
        Assert.Equal(HttpStatusCode.OK, (await KeyClient(live).GetAsync("/api/v1/projects")).StatusCode);
        await using (var db = fixture.CreateDbContext())
        {
            (await db.Users.SingleAsync(u => u.Id == userId)).IsDisabled = true;
            await db.SaveChangesAsync();
        }
        Assert.Equal(HttpStatusCode.Unauthorized, (await KeyClient(live).GetAsync("/api/v1/projects")).StatusCode);
    }

    [Fact]
    public async Task A_session_with_another_bearer_header_still_uses_the_session()
    {
        var (session, _) = await UserAsync();
        session.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "some-alert-token");
        Assert.Equal(HttpStatusCode.OK, (await session.GetAsync("/api/v1/projects")).StatusCode);
    }

    [Fact]
    public async Task Keys_are_validated_limited_and_private_to_their_owner()
    {
        var (session, _) = await UserAsync();
        Assert.Equal(HttpStatusCode.BadRequest, (await session.PostAsJsonAsync("/api/v1/account/api-keys", new { name = "", scope = "read" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await session.PostAsJsonAsync("/api/v1/account/api-keys", new { name = "x", scope = "admin" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await session.PostAsJsonAsync("/api/v1/account/api-keys", new { name = "x", scope = "read", expiresInDays = 400 })).StatusCode);
        for (var i = 0; i < 20; i++) await CreateKeyAsync(session);
        Assert.Equal(HttpStatusCode.Conflict, (await session.PostAsJsonAsync("/api/v1/account/api-keys", new { name = "one too many", scope = "read" })).StatusCode);

        var (other, _) = await UserAsync();
        var (otherId, _) = await CreateKeyAsync(other);
        Assert.Equal(HttpStatusCode.NotFound, (await session.DeleteAsync($"/api/v1/account/api-keys/{otherId}")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await fixture.CreateClient().GetAsync("/api/v1/account/api-keys")).StatusCode);
    }

    [Fact]
    public async Task An_administrators_key_cannot_reach_any_administrator_endpoint()
    {
        var (session, _) = await UserAsync(admin: true);
        var (_, victimId) = await UserAsync();
        var (_, token) = await CreateKeyAsync(session, "write");
        var key = KeyClient(token);
        Assert.Equal(HttpStatusCode.Forbidden, (await key.PostAsJsonAsync("/api/v1/users",
            new { email = $"x-{Guid.NewGuid():N}@example.test", displayName = "X", password = "test-password-123!", isAdmin = true })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await key.PostAsync($"/api/v1/users/{victimId}/reset-link", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await key.PostAsync($"/api/v1/users/{victimId}/reset-mfa", null)).StatusCode);
    }

    [Theory]
    [InlineData("logout-everywhere")]
    [InlineData("password")]
    public async Task Ending_every_session_also_revokes_the_users_keys(string how)
    {
        var (session, userId) = await UserAsync();
        var (_, token) = await CreateKeyAsync(session);
        Assert.Equal(HttpStatusCode.OK, (await KeyClient(token).GetAsync("/api/v1/projects")).StatusCode);
        var ended = how == "password"
            ? await session.PostAsJsonAsync("/api/v1/auth/password", new { currentPassword = PostgresFixture.TestPassword, newPassword = "another-password-456!" })
            : await session.PostAsync("/api/v1/auth/logout-everywhere", null);
        Assert.True(ended.IsSuccessStatusCode, await ended.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Unauthorized, (await KeyClient(token).GetAsync("/api/v1/projects")).StatusCode);
        await using var db = fixture.CreateDbContext();
        Assert.All(await db.ApiKeys.Where(k => k.UserId == userId).ToListAsync(), k => Assert.NotNull(k.RevokedAt));
    }

    [Fact]
    public async Task An_administrators_password_reset_revokes_the_users_keys()
    {
        var (session, userId) = await UserAsync();
        var (_, token) = await CreateKeyAsync(session);
        var (admin, _) = await UserAsync(admin: true);
        Assert.True((await admin.PostAsJsonAsync($"/api/v1/users/{userId}/reset-password", new { password = "reset-password-789!" })).IsSuccessStatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await KeyClient(token).GetAsync("/api/v1/projects")).StatusCode);
    }
}
