using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace HauntOps.Tests;

[Collection("postgres")]
public class SecurityTests(PostgresFixture fixture)
{
    [Fact]
    public async Task Api_responses_forbid_framing_sniffing_scripts_and_caching()
    {
        var (client, _) = await fixture.CreateSignedInClientAsync();
        foreach (var response in new[] { await client.GetAsync("/api/v1/projects"), await fixture.CreateClient().GetAsync("/api/v1/auth/me") })
        {
            Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
            Assert.Equal("DENY", response.Headers.GetValues("X-Frame-Options").Single());
            Assert.Equal("no-referrer", response.Headers.GetValues("Referrer-Policy").Single());
            Assert.Contains("default-src 'none'", response.Headers.GetValues("Content-Security-Policy").Single());
            Assert.True(response.Headers.CacheControl?.NoStore);
        }
    }

    [Theory]
    [InlineData("cross-site")]
    [InlineData("same-site")] // another port on the same host is "same-site" for SameSite cookies, so the cookie alone is not enough
    public async Task A_state_changing_request_from_another_site_cannot_use_the_session(string fetchSite)
    {
        var (client, _) = await fixture.CreateSignedInClientAsync();
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/projects") { Content = JsonContent.Create(new { name = "Forged project" }) };
        request.Headers.Add("Sec-Fetch-Site", fetchSite);
        var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);

        var projects = await client.GetFromJsonAsync<JsonElement>("/api/v1/projects");
        Assert.DoesNotContain(projects.EnumerateArray(), p => p.GetProperty("name").GetString() == "Forged project");
    }

    [Fact]
    public async Task Same_origin_requests_and_clients_without_a_session_are_not_blocked()
    {
        var (client, _) = await fixture.CreateSignedInClientAsync();
        var sameOrigin = new HttpRequestMessage(HttpMethod.Post, "/api/v1/projects") { Content = JsonContent.Create(new { name = "Same origin project" }) };
        sameOrigin.Headers.Add("Sec-Fetch-Site", "same-origin");
        Assert.Equal(HttpStatusCode.Created, (await client.SendAsync(sameOrigin)).StatusCode);

        // No session cookie: the cross-site check does not apply (the endpoint does its own authentication).
        var anonymous = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/webhooks/alerts/{Guid.NewGuid()}") { Content = JsonContent.Create(new { title = "x" }) };
        anonymous.Headers.Add("Sec-Fetch-Site", "cross-site");
        Assert.Equal(HttpStatusCode.Unauthorized, (await fixture.CreateClient().SendAsync(anonymous)).StatusCode);
    }

    [Fact]
    public async Task Repeated_wrong_passwords_lock_that_account_only_whatever_the_client_address()
    {
        var locked = $"locked-{Guid.NewGuid():N}@example.test";
        var other = $"other-{Guid.NewGuid():N}@example.test";
        await fixture.CreateSignedInClientAsync(locked);
        await fixture.CreateSignedInClientAsync(other);
        var client = fixture.CreateClient();

        for (var i = 0; i < 10; i++)
            Assert.Equal(HttpStatusCode.Unauthorized,
                (await client.PostAsJsonAsync("/api/v1/auth/login", new { email = locked, password = $"wrong-{i}" })).StatusCode);

        // Now even the right password is refused for a while, with a hint when to retry.
        var refused = await client.PostAsJsonAsync("/api/v1/auth/login", new { email = locked, password = PostgresFixture.TestPassword });
        Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);
        Assert.True(refused.Headers.RetryAfter?.Delta > TimeSpan.Zero);

        // Another account is unaffected, and an unknown email gets the same answers as a known one.
        Assert.Equal(HttpStatusCode.OK,
            (await client.PostAsJsonAsync("/api/v1/auth/login", new { email = other, password = PostgresFixture.TestPassword })).StatusCode);
        var unknown = $"unknown-{Guid.NewGuid():N}@example.test";
        for (var i = 0; i < 10; i++) await client.PostAsJsonAsync("/api/v1/auth/login", new { email = unknown, password = "wrong" });
        Assert.Equal(HttpStatusCode.TooManyRequests,
            (await client.PostAsJsonAsync("/api/v1/auth/login", new { email = unknown, password = "wrong" })).StatusCode);
    }

    [Fact]
    public async Task Changing_the_password_ends_the_users_other_sessions_but_keeps_this_one()
    {
        var email = $"sessions-{Guid.NewGuid():N}@example.test";
        var (first, _) = await fixture.CreateSignedInClientAsync(email, origin: HauntOps.Domain.DataOrigin.Live);
        var second = fixture.CreateClient();
        (await second.PostAsJsonAsync("/api/v1/auth/login", new { email, password = PostgresFixture.TestPassword })).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.OK, (await second.GetAsync("/api/v1/auth/me")).StatusCode);

        // Test values only.
        var changed = await first.PostAsJsonAsync("/api/v1/auth/password",
            new { currentPassword = PostgresFixture.TestPassword, newPassword = "a-new-test-password-456" });
        Assert.Equal(HttpStatusCode.NoContent, changed.StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await first.GetAsync("/api/v1/auth/me")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await second.GetAsync("/api/v1/auth/me")).StatusCode);
    }

    [Fact]
    public async Task A_session_ends_when_its_user_is_deleted()
    {
        var (client, userId) = await fixture.CreateSignedInClientAsync();
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/v1/auth/me")).StatusCode);
        await using (var db = fixture.CreateDbContext())
        {
            db.Users.Remove((await db.Users.FindAsync(userId))!);
            await db.SaveChangesAsync();
        }
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/projects")).StatusCode);
    }

    [Fact]
    public async Task Actions_with_side_effects_are_rate_limited_per_user()
    {
        using var limited = fixture.WithWebHostBuilder(b => b.UseSetting("RateLimit:ActionsPerMinute", "2"));
        var email = $"actions-{Guid.NewGuid():N}@example.test";
        var (owner, _) = await fixture.CreateSignedInClientAsync(email);
        var project = (await (await owner.PostAsJsonAsync("/api/v1/projects", new { name = "Rate limited project" }))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        var client = limited.CreateClient();
        (await client.PostAsJsonAsync("/api/v1/auth/login", new { email, password = PostgresFixture.TestPassword })).EnsureSuccessStatusCode();
        var statuses = new List<HttpStatusCode>();
        for (var i = 0; i < 3; i++) statuses.Add((await client.PostAsync($"/api/v1/projects/{project}/discover", null)).StatusCode);
        Assert.DoesNotContain(HttpStatusCode.TooManyRequests, statuses.Take(2));
        Assert.Equal(HttpStatusCode.TooManyRequests, statuses[2]);
        // Reading is not limited by this policy.
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/api/v1/projects/{project}")).StatusCode);
    }
}
