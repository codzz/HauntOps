using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HauntOps.Domain;
using Microsoft.EntityFrameworkCore;

namespace HauntOps.Tests;

/// <summary>
/// A password an administrator chose must be replaced before the account does anything else, through the API too:
/// the web app's redirect to Settings is not the only guard.
/// </summary>
[Collection("postgres")]
public class MustChangePasswordTests(PostgresFixture fixture)
{
    [Fact]
    public async Task A_temporary_password_only_allows_changing_it()
    {
        var (client, userId) = await fixture.CreateSignedInClientAsync(null, false, DataOrigin.Live);
        await using (var db = fixture.CreateDbContext())
        {
            (await db.Users.SingleAsync(u => u.Id == userId)).MustChangePassword = true;
            await db.SaveChangesAsync();
        }

        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/v1/projects")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync("/api/v1/projects", new { name = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync("/api/v1/account/api-keys", new { name = "k", scope = "write" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/v1/incidents")).StatusCode);

        var me = await client.GetFromJsonAsync<JsonElement>("/api/v1/auth/me");
        Assert.True(me.GetProperty("mustChangePassword").GetBoolean());
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/v1/config")).StatusCode);

        // "Changing" it to the same value does not count: the password an administrator knows must stop working.
        var same = await client.PostAsJsonAsync("/api/v1/auth/password",
            new { currentPassword = PostgresFixture.TestPassword, newPassword = PostgresFixture.TestPassword });
        Assert.Equal(HttpStatusCode.BadRequest, same.StatusCode);
        Assert.Contains("newPassword", await same.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/v1/projects")).StatusCode);

        var changed = await client.PostAsJsonAsync("/api/v1/auth/password",
            new { currentPassword = PostgresFixture.TestPassword, newPassword = "a-new-password-456!" });
        Assert.Equal(HttpStatusCode.NoContent, changed.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/v1/projects")).StatusCode);
    }

    [Fact]
    public async Task Signing_out_still_works_with_a_temporary_password()
    {
        var (client, userId) = await fixture.CreateSignedInClientAsync(null, false, DataOrigin.Live);
        await using (var db = fixture.CreateDbContext())
        {
            (await db.Users.SingleAsync(u => u.Id == userId)).MustChangePassword = true;
            await db.SaveChangesAsync();
        }
        Assert.True((await client.PostAsync("/api/v1/auth/logout", null)).IsSuccessStatusCode);
    }
}
