using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HauntOps.Domain;
using Microsoft.AspNetCore.Hosting;

namespace HauntOps.Tests;

/// <summary>Changing the account email, confirmed by a link to the new address. Accounts and links are test values.</summary>
[Collection("postgres")]
public class EmailChangeTests(PostgresFixture fixture)
{
    private static string NewEmail() => $"changed-{Guid.NewGuid():N}@example.test";

    private async Task<(HttpClient Client, Guid Id, string Email)> UserAsync(DataOrigin origin = DataOrigin.Live)
    {
        var email = $"before-{Guid.NewGuid():N}@example.test";
        var (client, id) = await fixture.CreateSignedInClientAsync(email, false, origin);
        return (client, id, email);
    }

    private static Task<HttpResponseMessage> RequestChangeAsync(HttpClient client, string newEmail, string password = PostgresFixture.TestPassword) =>
        client.PostAsJsonAsync("/api/v1/auth/email", new { newEmail, currentPassword = password });

    private static async Task<string> EmailOf(HttpClient client) =>
        (await client.GetFromJsonAsync<JsonElement>("/api/v1/auth/me")).GetProperty("email").GetString()!;

    [Fact]
    public async Task The_address_changes_only_after_the_new_one_confirms_and_the_old_one_is_told()
    {
        var (client, _, oldEmail) = await UserAsync();
        var newEmail = NewEmail();

        var requested = await RequestChangeAsync(client, newEmail);
        Assert.Equal(HttpStatusCode.Accepted, requested.StatusCode);
        Assert.Equal(oldEmail, await EmailOf(client));
        Assert.Single(fixture.Email.To(oldEmail));
        Assert.DoesNotContain("#token=", fixture.Email.To(oldEmail)[0].Body); // the notice carries no link

        var confirmed = await fixture.CreateClient().PostAsJsonAsync("/api/v1/auth/email/confirm", new { token = fixture.Email.LatestToken(newEmail) });
        Assert.Equal(HttpStatusCode.OK, confirmed.StatusCode);
        var fresh = fixture.CreateClient();
        var login = await fresh.PostAsJsonAsync("/api/v1/auth/login", new { email = newEmail, password = PostgresFixture.TestPassword });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        Assert.Equal(newEmail, await EmailOf(fresh));
    }

    [Fact]
    public async Task A_wrong_password_is_refused()
    {
        var (client, _, _) = await UserAsync();
        var newEmail = NewEmail();
        Assert.Equal(HttpStatusCode.BadRequest, (await RequestChangeAsync(client, newEmail, "not-my-password-at-all")).StatusCode);
        Assert.Empty(fixture.Email.To(newEmail));
    }

    [Fact]
    public async Task A_taken_address_is_refused_when_asked_and_when_confirmed()
    {
        var (client, _, _) = await UserAsync();
        var (_, _, taken) = await UserAsync();
        Assert.Equal(HttpStatusCode.Conflict, (await RequestChangeAsync(client, taken)).StatusCode);

        var newEmail = NewEmail();
        await RequestChangeAsync(client, newEmail);
        await fixture.CreateSignedInClientAsync(newEmail, false, DataOrigin.Live); // taken meanwhile
        var confirmed = await fixture.CreateClient().PostAsJsonAsync("/api/v1/auth/email/confirm", new { token = fixture.Email.LatestToken(newEmail) });
        Assert.Equal(HttpStatusCode.Conflict, confirmed.StatusCode);
    }

    [Fact]
    public async Task A_confirmation_link_works_once()
    {
        var (client, _, _) = await UserAsync();
        var newEmail = NewEmail();
        await RequestChangeAsync(client, newEmail);
        var token = fixture.Email.LatestToken(newEmail);
        Assert.Equal(HttpStatusCode.OK, (await fixture.CreateClient().PostAsJsonAsync("/api/v1/auth/email/confirm", new { token })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await fixture.CreateClient().PostAsJsonAsync("/api/v1/auth/email/confirm", new { token })).StatusCode);
    }

    [Fact]
    public async Task The_demo_account_cannot_change_its_email()
    {
        var (client, _, _) = await UserAsync(DataOrigin.Demo);
        Assert.Equal(HttpStatusCode.BadRequest, (await RequestChangeAsync(client, NewEmail())).StatusCode);
    }

    [Fact]
    public async Task Without_smtp_the_address_changes_at_once()
    {
        await using var noSmtp = fixture.WithWebHostBuilder(b => b.UseSetting("HAUNTOPS_SMTP_HOST", ""));
        var (signedIn, _, _) = await UserAsync();
        var newEmail = NewEmail();
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/email")
        {
            Content = JsonContent.Create(new { newEmail, currentPassword = PostgresFixture.TestPassword })
        };
        request.Headers.Add("Cookie", fixture.SessionCookieFor(signedIn));

        var response = await noSmtp.CreateClient().SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(newEmail, (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("email").GetString());
        // This request's session got a fresh cookie; other sessions (the one the test signed in with) ended.
        Assert.Contains(response.Headers.GetValues("Set-Cookie"), c => c.StartsWith("hauntops.auth="));
        Assert.Equal(HttpStatusCode.Unauthorized, (await signedIn.GetAsync("/api/v1/auth/me")).StatusCode);
        Assert.Empty(fixture.Email.To(newEmail));
    }

    [Fact]
    public async Task An_administrator_changes_a_users_email_directly()
    {
        var (admin, _) = await fixture.CreateSignedInClientAsync(null, true, DataOrigin.Live);
        var (user, id, _) = await UserAsync();
        var newEmail = NewEmail();
        var response = await admin.PatchAsJsonAsync($"/api/v1/users/{id}", new { email = newEmail });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(newEmail, await EmailOf(user));

        var (_, _, taken) = await UserAsync();
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PatchAsJsonAsync($"/api/v1/users/{id}", new { email = taken })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PatchAsJsonAsync($"/api/v1/users/{id}", new { email = "nope" })).StatusCode);
    }

    [Fact]
    public async Task A_confirmation_link_stops_working_after_the_password_changes()
    {
        var (client, _, oldEmail) = await UserAsync();
        var newEmail = NewEmail();
        await RequestChangeAsync(client, newEmail);
        var token = fixture.Email.LatestToken(newEmail);
        var changed = await client.PostAsJsonAsync("/api/v1/auth/password",
            new { currentPassword = PostgresFixture.TestPassword, newPassword = "a-changed-password-77" });
        Assert.Equal(HttpStatusCode.NoContent, changed.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await fixture.CreateClient().PostAsJsonAsync("/api/v1/auth/email/confirm", new { token })).StatusCode);
        Assert.Equal(oldEmail, await EmailOf(client));
    }

    [Fact]
    public async Task A_newer_request_replaces_the_older_link()
    {
        var (client, _, _) = await UserAsync();
        var first = NewEmail();
        var second = NewEmail();
        await RequestChangeAsync(client, first);
        await RequestChangeAsync(client, second);
        var stale = await fixture.CreateClient().PostAsJsonAsync("/api/v1/auth/email/confirm", new { token = fixture.Email.LatestToken(first) });
        Assert.Equal(HttpStatusCode.BadRequest, stale.StatusCode);
        var fresh = await fixture.CreateClient().PostAsJsonAsync("/api/v1/auth/email/confirm", new { token = fixture.Email.LatestToken(second) });
        Assert.Equal(HttpStatusCode.OK, fresh.StatusCode);
    }

    [Fact]
    public async Task Confirming_ends_the_sessions_signed_in_with_the_old_address()
    {
        var (client, _, _) = await UserAsync();
        var newEmail = NewEmail();
        await RequestChangeAsync(client, newEmail);
        await fixture.CreateClient().PostAsJsonAsync("/api/v1/auth/email/confirm", new { token = fixture.Email.LatestToken(newEmail) });
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/auth/me")).StatusCode);
    }

    [Fact]
    public async Task With_single_sign_on_and_no_email_people_cannot_set_an_unconfirmed_address()
    {
        await using var app = fixture.WithWebHostBuilder(b =>
        {
            b.UseSetting("HAUNTOPS_SMTP_HOST", "");
            b.UseSetting("HAUNTOPS_OIDC_AUTHORITY", "https://idp.example.test");
            b.UseSetting("HAUNTOPS_OIDC_CLIENT_ID", "hauntops-test-client");
        });
        var (signedIn, _, oldEmail) = await UserAsync();
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/email")
        {
            Content = JsonContent.Create(new { newEmail = NewEmail(), currentPassword = PostgresFixture.TestPassword })
        };
        request.Headers.Add("Cookie", fixture.SessionCookieFor(signedIn));
        Assert.Equal(HttpStatusCode.Conflict, (await app.CreateClient().SendAsync(request)).StatusCode);
        Assert.Equal(oldEmail, await EmailOf(signedIn));
    }
}
