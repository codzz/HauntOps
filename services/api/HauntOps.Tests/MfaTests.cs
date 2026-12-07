using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HauntOps.Api.Auth;
using HauntOps.Domain;
using Microsoft.EntityFrameworkCore;

namespace HauntOps.Tests;

/// <summary>Two-step sign-in with an authenticator app and recovery codes. Accounts, secrets and codes are test values.</summary>
[Collection("postgres")]
public class MfaTests(PostgresFixture fixture)
{
    private static long Step => DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 30;

    private sealed record Enrolled(HttpClient Client, Guid Id, string Email, byte[] Secret, string[] RecoveryCodes);

    private async Task<Enrolled> EnrolledUserAsync()
    {
        var email = $"mfa-{Guid.NewGuid():N}@example.test";
        var (client, id) = await fixture.CreateSignedInClientAsync(email, false, DataOrigin.Live);
        var setup = await (await client.PostAsJsonAsync("/api/v1/auth/mfa/setup", new { password = PostgresFixture.TestPassword }))
            .Content.ReadFromJsonAsync<JsonElement>();
        var secret = Totp.FromBase32(setup.GetProperty("secret").GetString()!);
        Assert.StartsWith("otpauth://totp/", setup.GetProperty("otpauthUri").GetString());

        // The code from the step before now, so the following sign-ins can use the current and next steps.
        var enabled = await client.PostAsJsonAsync("/api/v1/auth/mfa/enable", new { code = Totp.Compute(secret, Step - 1) });
        Assert.Equal(HttpStatusCode.OK, enabled.StatusCode);
        var codes = (await enabled.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("recoveryCodes")
            .EnumerateArray().Select(c => c.GetString()!).ToArray();
        Assert.Equal(10, codes.Length);
        return new Enrolled(client, id, email, secret, codes);
    }

    private async Task<HttpClient> PasswordStepAsync(string email)
    {
        var client = fixture.CreateClient();
        var response = await client.PostAsJsonAsync("/api/v1/auth/login", new { email, password = PostgresFixture.TestPassword });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True((await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("mfaRequired").GetBoolean());
        return client;
    }

    [Fact]
    public async Task A_password_alone_does_not_sign_in_and_the_code_finishes_it()
    {
        var user = await EnrolledUserAsync();
        Assert.True((await user.Client.GetFromJsonAsync<JsonElement>("/api/v1/auth/me")).GetProperty("mfaEnabled").GetBoolean());

        var client = await PasswordStepAsync(user.Email);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/auth/me")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/projects")).StatusCode);

        var finished = await client.PostAsJsonAsync("/api/v1/auth/login/mfa", new { code = Totp.Compute(user.Secret, Step) });
        Assert.Equal(HttpStatusCode.OK, finished.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/v1/auth/me")).StatusCode);
    }

    [Fact]
    public async Task A_code_is_accepted_only_once()
    {
        var user = await EnrolledUserAsync();
        var code = Totp.Compute(user.Secret, Step);
        var first = await PasswordStepAsync(user.Email);
        Assert.Equal(HttpStatusCode.OK, (await first.PostAsJsonAsync("/api/v1/auth/login/mfa", new { code })).StatusCode);
        var second = await PasswordStepAsync(user.Email);
        Assert.Equal(HttpStatusCode.Unauthorized, (await second.PostAsJsonAsync("/api/v1/auth/login/mfa", new { code })).StatusCode);
    }

    [Fact]
    public async Task The_second_step_needs_the_password_step_first()
    {
        var user = await EnrolledUserAsync();
        var response = await fixture.CreateClient().PostAsJsonAsync("/api/v1/auth/login/mfa", new { code = Totp.Compute(user.Secret, Step) });
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task A_recovery_code_works_once()
    {
        var user = await EnrolledUserAsync();
        var client = await PasswordStepAsync(user.Email);
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/v1/auth/login/mfa", new { code = user.RecoveryCodes[0] })).StatusCode);
        var again = await PasswordStepAsync(user.Email);
        Assert.Equal(HttpStatusCode.Unauthorized, (await again.PostAsJsonAsync("/api/v1/auth/login/mfa", new { code = user.RecoveryCodes[0] })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await again.PostAsJsonAsync("/api/v1/auth/login/mfa", new { code = user.RecoveryCodes[1].ToUpperInvariant() })).StatusCode);
    }

    [Fact]
    public async Task Wrong_codes_lock_the_account_like_wrong_passwords()
    {
        var user = await EnrolledUserAsync();
        var client = await PasswordStepAsync(user.Email);
        HttpStatusCode last = HttpStatusCode.OK;
        for (var i = 0; i < 12 && last != HttpStatusCode.TooManyRequests; i++)
            last = (await client.PostAsJsonAsync("/api/v1/auth/login/mfa", new { code = "000000" })).StatusCode;
        Assert.Equal(HttpStatusCode.TooManyRequests, last);
        // Locked: even the right code waits, and so does the password.
        Assert.Equal(HttpStatusCode.TooManyRequests,
            (await client.PostAsJsonAsync("/api/v1/auth/login/mfa", new { code = Totp.Compute(user.Secret, Step) })).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests,
            (await fixture.CreateClient().PostAsJsonAsync("/api/v1/auth/login", new { email = user.Email, password = PostgresFixture.TestPassword })).StatusCode);
    }

    [Fact]
    public async Task Turning_it_off_needs_the_password_and_a_code()
    {
        var user = await EnrolledUserAsync();
        Assert.Equal(HttpStatusCode.BadRequest,
            (await user.Client.PostAsJsonAsync("/api/v1/auth/mfa/disable", new { password = "wrong-password-here", code = user.RecoveryCodes[0] })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await user.Client.PostAsJsonAsync("/api/v1/auth/mfa/disable", new { password = PostgresFixture.TestPassword, code = "000000" })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent,
            (await user.Client.PostAsJsonAsync("/api/v1/auth/mfa/disable", new { password = PostgresFixture.TestPassword, code = user.RecoveryCodes[0] })).StatusCode);

        var login = await fixture.CreateClient().PostAsJsonAsync("/api/v1/auth/login", new { email = user.Email, password = PostgresFixture.TestPassword });
        Assert.False((await login.Content.ReadFromJsonAsync<JsonElement>()).TryGetProperty("mfaRequired", out var required) && required.GetBoolean());
    }

    [Fact]
    public async Task New_recovery_codes_replace_the_old_ones()
    {
        var user = await EnrolledUserAsync();
        var response = await user.Client.PostAsJsonAsync("/api/v1/auth/mfa/recovery-codes",
            new { password = PostgresFixture.TestPassword, code = user.RecoveryCodes[0] });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var fresh = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("recoveryCodes").EnumerateArray().Select(c => c.GetString()!).ToArray();

        var client = await PasswordStepAsync(user.Email);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync("/api/v1/auth/login/mfa", new { code = user.RecoveryCodes[2] })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/v1/auth/login/mfa", new { code = fresh[0] })).StatusCode);
    }

    [Fact]
    public async Task An_administrator_turns_it_off_for_someone_who_lost_the_device()
    {
        var user = await EnrolledUserAsync();
        var (admin, _) = await fixture.CreateSignedInClientAsync(null, true, DataOrigin.Live);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsync($"/api/v1/users/{user.Id}/reset-mfa", null)).StatusCode);

        var login = await fixture.CreateClient().PostAsJsonAsync("/api/v1/auth/login", new { email = user.Email, password = PostgresFixture.TestPassword });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        Assert.False((await login.Content.ReadFromJsonAsync<JsonElement>()).TryGetProperty("mfaRequired", out var required) && required.GetBoolean());
        await using var db = fixture.CreateDbContext();
        Assert.True(await db.AuditEvents.AnyAsync(a => a.Action == "user.mfa_reset" && a.TargetId == user.Id.ToString()));

        var (member, _) = await fixture.CreateSignedInClientAsync(null, false, DataOrigin.Live);
        Assert.Equal(HttpStatusCode.Forbidden, (await member.PostAsync($"/api/v1/users/{user.Id}/reset-mfa", null)).StatusCode);
    }

    [Fact]
    public async Task Enabling_needs_a_correct_code_and_the_secret_is_stored_encrypted()
    {
        var email = $"mfa-{Guid.NewGuid():N}@example.test";
        var (client, id) = await fixture.CreateSignedInClientAsync(email, false, DataOrigin.Live);
        var setup = await (await client.PostAsJsonAsync("/api/v1/auth/mfa/setup", new { password = PostgresFixture.TestPassword }))
            .Content.ReadFromJsonAsync<JsonElement>();
        var secretText = setup.GetProperty("secret").GetString()!;
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/v1/auth/mfa/enable", new { code = "000000" })).StatusCode);

        await using var db = fixture.CreateDbContext();
        var stored = await db.Users.SingleAsync(u => u.Id == id);
        Assert.Null(stored.TotpEnabledAt);
        Assert.NotNull(stored.TotpSecret);
        Assert.DoesNotContain(secretText, stored.TotpSecret);
    }

    [Fact]
    public async Task The_demo_account_cannot_turn_it_on()
    {
        var (demo, _) = await fixture.CreateSignedInClientAsync(null, false, DataOrigin.Demo);
        Assert.Equal(HttpStatusCode.BadRequest, (await demo.PostAsJsonAsync("/api/v1/auth/mfa/setup", new { password = "anything" })).StatusCode);
    }

    [Fact]
    public async Task Setting_it_up_needs_the_password()
    {
        var (client, _) = await fixture.CreateSignedInClientAsync($"mfa-{Guid.NewGuid():N}@example.test", false, DataOrigin.Live);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/v1/auth/mfa/setup", new { password = "not-the-password" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsync("/api/v1/auth/mfa/setup", JsonContent.Create(new { }))).StatusCode);
    }

    [Fact]
    public async Task Turning_it_on_ends_other_sessions_and_keeps_this_one()
    {
        var email = $"mfa-{Guid.NewGuid():N}@example.test";
        var (client, _) = await fixture.CreateSignedInClientAsync(email, false, DataOrigin.Live);
        var other = fixture.CreateClient();
        await other.PostAsJsonAsync("/api/v1/auth/login", new { email, password = PostgresFixture.TestPassword });
        Assert.Equal(HttpStatusCode.OK, (await other.GetAsync("/api/v1/auth/me")).StatusCode);

        var setup = await (await client.PostAsJsonAsync("/api/v1/auth/mfa/setup", new { password = PostgresFixture.TestPassword }))
            .Content.ReadFromJsonAsync<JsonElement>();
        var secret = Totp.FromBase32(setup.GetProperty("secret").GetString()!);
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/v1/auth/mfa/enable", new { code = Totp.Compute(secret, Step) })).StatusCode);

        Assert.Equal(HttpStatusCode.Unauthorized, (await other.GetAsync("/api/v1/auth/me")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/v1/auth/me")).StatusCode);
    }

    [Fact]
    public async Task Wrong_codes_when_turning_it_off_lock_the_account()
    {
        var user = await EnrolledUserAsync();
        HttpStatusCode last = HttpStatusCode.OK;
        for (var i = 0; i < 12 && last != HttpStatusCode.TooManyRequests; i++)
            last = (await user.Client.PostAsJsonAsync("/api/v1/auth/mfa/disable", new { password = PostgresFixture.TestPassword, code = "000000" })).StatusCode;
        Assert.Equal(HttpStatusCode.TooManyRequests, last);
        Assert.Equal(HttpStatusCode.TooManyRequests,
            (await fixture.CreateClient().PostAsJsonAsync("/api/v1/auth/login", new { email = user.Email, password = PostgresFixture.TestPassword })).StatusCode);
    }

    [Fact]
    public async Task A_recovery_code_sent_twice_at_the_same_time_signs_in_once()
    {
        var user = await EnrolledUserAsync();
        var clients = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => PasswordStepAsync(user.Email)));
        var results = await Task.WhenAll(clients.Select(c => c.PostAsJsonAsync("/api/v1/auth/login/mfa", new { code = user.RecoveryCodes[0] })));
        Assert.Single(results, r => r.StatusCode == HttpStatusCode.OK);
    }
}
