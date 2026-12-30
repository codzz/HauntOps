using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HauntOps.Domain;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;

namespace HauntOps.Tests;

/// <summary>Forgot password, reset links by email and by an administrator. Accounts, passwords and links are test values.</summary>
[Collection("postgres")]
public class PasswordResetTests(PostgresFixture fixture)
{
    private const string NewPassword = "a-brand-new-password-7";

    private async Task<(HttpClient Client, Guid Id, string Email)> UserAsync(bool admin = false, DataOrigin origin = DataOrigin.Live)
    {
        var email = $"reset-{Guid.NewGuid():N}@example.test";
        var (client, id) = await fixture.CreateSignedInClientAsync(email, admin, origin);
        return (client, id, email);
    }

    private Task<HttpResponseMessage> ForgotAsync(string email) =>
        fixture.CreateClient().PostAsJsonAsync("/api/v1/auth/forgot-password", new { email });

    /// <summary>Asks for a reset email, waits for it and returns the token in its link.</summary>
    private async Task<string?> ForgotTokenAsync(string email)
    {
        Assert.Equal(HttpStatusCode.Accepted, (await ForgotAsync(email)).StatusCode);
        await fixture.Email.WaitForAsync(email);
        return fixture.Email.LatestToken(email);
    }

    private Task<HttpResponseMessage> ResetAsync(string? token, string password = NewPassword) =>
        fixture.CreateClient().PostAsJsonAsync("/api/v1/auth/reset-password", new { token, password });

    private Task<HttpResponseMessage> LoginAsync(string email, string password) =>
        fixture.CreateClient().PostAsJsonAsync("/api/v1/auth/login", new { email, password });

    [Fact]
    public async Task Forgot_password_answers_the_same_for_unknown_and_known_emails_and_only_mails_the_account()
    {
        var (_, _, email) = await UserAsync();
        var unknown = $"nobody-{Guid.NewGuid():N}@example.test";

        Assert.Equal(HttpStatusCode.Accepted, (await ForgotAsync(unknown)).StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, (await ForgotAsync(email)).StatusCode);
        // Requests are handled in order, so once this email arrives the unknown address has been handled too.
        Assert.Single(await fixture.Email.WaitForAsync(email));
        Assert.Empty(fixture.Email.To(unknown));
        Assert.Contains($"{PostgresFixture.PublicUrl}/reset-password#token=", fixture.Email.To(email)[0].Body);
    }

    [Fact]
    public async Task The_link_sets_a_new_password_and_ends_old_sessions()
    {
        var (oldSession, _, email) = await UserAsync();
        var token = await ForgotTokenAsync(email);

        Assert.Equal(HttpStatusCode.NoContent, (await ResetAsync(token)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await oldSession.GetAsync("/api/v1/auth/me")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await LoginAsync(email, NewPassword)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await LoginAsync(email, PostgresFixture.TestPassword)).StatusCode);
    }

    [Fact]
    public async Task A_link_works_once()
    {
        var (_, _, email) = await UserAsync();
        var token = await ForgotTokenAsync(email);
        await ResetAsync(token);
        var again = await ResetAsync(token, "yet-another-password-9");
        Assert.Equal(HttpStatusCode.BadRequest, again.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await LoginAsync(email, NewPassword)).StatusCode);
    }

    [Fact]
    public async Task A_link_stops_working_after_the_password_changes_another_way()
    {
        var (client, _, email) = await UserAsync();
        var token = await ForgotTokenAsync(email);
        var changed = await client.PostAsJsonAsync("/api/v1/auth/password",
            new { currentPassword = PostgresFixture.TestPassword, newPassword = "changed-the-usual-way-1" });
        Assert.Equal(HttpStatusCode.NoContent, changed.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await ResetAsync(token)).StatusCode);
    }

    [Fact]
    public async Task An_expired_link_fails()
    {
        var (_, id, email) = await UserAsync();
        var token = await ForgotTokenAsync(email);
        await using (var db = fixture.CreateDbContext())
            await db.AccountTokens.Where(t => t.UserId == id).ExecuteUpdateAsync(s => s.SetProperty(t => t.ExpiresAt, DateTimeOffset.UtcNow.AddMinutes(-1)));
        Assert.Equal(HttpStatusCode.BadRequest, (await ResetAsync(token)).StatusCode);
    }

    [Fact]
    public async Task A_weak_new_password_is_refused_and_the_link_stays_usable()
    {
        var (_, _, email) = await UserAsync();
        var token = await ForgotTokenAsync(email);
        Assert.Equal(HttpStatusCode.BadRequest, (await ResetAsync(token, "short")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await ResetAsync(token)).StatusCode);
    }

    [Fact]
    public async Task Disabled_and_demo_accounts_get_no_email()
    {
        var (admin, _, _) = await UserAsync(admin: true);
        var (_, disabledId, disabledEmail) = await UserAsync();
        await admin.PatchAsJsonAsync($"/api/v1/users/{disabledId}", new { disabled = true });
        var (_, _, demoEmail) = await UserAsync(origin: DataOrigin.Demo);
        var (_, _, activeEmail) = await UserAsync();

        Assert.Equal(HttpStatusCode.Accepted, (await ForgotAsync(disabledEmail)).StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, (await ForgotAsync(demoEmail)).StatusCode);
        await ForgotTokenAsync(activeEmail); // handled after the two above
        Assert.Empty(fixture.Email.To(disabledEmail));
        Assert.Empty(fixture.Email.To(demoEmail));
    }

    [Fact]
    public async Task An_administrator_gets_a_reset_link_to_pass_on()
    {
        var (admin, _, _) = await UserAsync(admin: true);
        var (_, userId, email) = await UserAsync();

        var response = await admin.PostAsync($"/api/v1/users/{userId}/reset-link", null);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        var link = body.GetProperty("link").GetString()!;
        Assert.True(body.GetProperty("emailed").GetBoolean());
        var token = Uri.UnescapeDataString(link[(link.IndexOf("#token=", StringComparison.Ordinal) + 7)..]);

        Assert.Equal(HttpStatusCode.NoContent, (await ResetAsync(token)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await LoginAsync(email, NewPassword)).StatusCode);
    }

    [Fact]
    public async Task Only_administrators_get_reset_links()
    {
        var (member, _, _) = await UserAsync();
        var (_, otherId, _) = await UserAsync();
        Assert.Equal(HttpStatusCode.Forbidden, (await member.PostAsync($"/api/v1/users/{otherId}/reset-link", null)).StatusCode);
    }

    [Fact]
    public async Task Without_smtp_nothing_is_mailed_but_the_administrator_link_still_works()
    {
        await using var noSmtp = fixture.WithWebHostBuilder(b => b.UseSetting("HAUNTOPS_SMTP_HOST", ""));
        var (_, _, email) = await UserAsync();
        var (admin, _, _) = await UserAsync(admin: true);
        var adminCookie = fixture.SessionCookieFor(admin);
        var client = noSmtp.CreateClient();

        var config = await client.GetFromJsonAsync<JsonElement>("/api/v1/config");
        Assert.False(config.GetProperty("emailEnabled").GetBoolean());

        Assert.Equal(HttpStatusCode.Accepted, (await client.PostAsJsonAsync("/api/v1/auth/forgot-password", new { email })).StatusCode);
        Assert.Empty(fixture.Email.To(email));

        await using var db = fixture.CreateDbContext();
        var userId = (await db.Users.SingleAsync(u => u.Email == email)).Id;
        var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/users/{userId}/reset-link");
        request.Headers.Add("Cookie", adminCookie);
        var body = await (await client.SendAsync(request)).Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(body.GetProperty("emailed").GetBoolean());
        Assert.StartsWith($"{PostgresFixture.PublicUrl}/reset-password#token=", body.GetProperty("link").GetString());
        Assert.Empty(fixture.Email.To(email));
    }

    [Fact]
    public async Task A_link_used_twice_at_the_same_time_works_once()
    {
        var (_, _, email) = await UserAsync();
        var token = await ForgotTokenAsync(email);
        var results = await Task.WhenAll(Enumerable.Range(0, 6).Select(i => ResetAsync(token, $"concurrent-password-{i}-xyz")));
        Assert.Single(results, r => r.StatusCode == HttpStatusCode.NoContent);
    }
}
