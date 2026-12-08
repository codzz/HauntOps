using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace HauntOps.Tests;

/// <summary>
/// Browser requests reach the API through the web container, so the sign-in limit must count each real client (from
/// the outer proxy's X-Forwarded-For) separately. Otherwise one anonymous script locks every user out of sign-in.
/// </summary>
[Collection("postgres")]
public class SignInLimitTests(PostgresFixture fixture)
{
    /// <summary>Every request arrives from one private address, as browser requests do through the web container.</summary>
    private sealed class FromWebContainer(string address) : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((ctx, nextMiddleware) =>
            {
                ctx.Connection.RemoteIpAddress = System.Net.IPAddress.Parse(address);
                return nextMiddleware(ctx);
            });
            next(app);
        };
    }

    private Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> Factory(params (string Key, string Value)[] settings) =>
        FactoryFrom("172.18.0.5", settings);

    private Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> FactoryFrom(string address, params (string Key, string Value)[] settings) =>
        fixture.WithWebHostBuilder(b =>
        {
            foreach (var (key, value) in settings) b.UseSetting(key, value);
            b.ConfigureServices(s => s.AddSingleton<IStartupFilter>(new FromWebContainer(address)));
        });

    [Fact]
    public async Task The_web_container_seen_as_an_ipv4_mapped_ipv6_address_is_trusted_too()
    {
        // Kestrel listening on IPv6 reports IPv4 peers as ::ffff:a.b.c.d, as in the Compose stack.
        await using var factory = FactoryFrom("::ffff:172.18.0.5", ("RateLimit:AuthPerMinute", "3"));
        var client = factory.CreateClient();
        var codes = new List<HttpStatusCode>();
        for (var i = 0; i < 5; i++) codes.Add((await client.SendAsync(Login("203.0.113.77"))).StatusCode);
        Assert.Contains(HttpStatusCode.TooManyRequests, codes);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.SendAsync(Login("198.51.100.77"))).StatusCode);
    }

    [Fact]
    public async Task A_public_peer_cannot_choose_its_own_client_address()
    {
        // Only the web container (a private address) is trusted to say who the client is.
        await using var factory = FactoryFrom("8.8.8.8", ("RateLimit:AuthPerMinute", "3"));
        var client = factory.CreateClient();
        var codes = new List<HttpStatusCode>();
        for (var i = 0; i < 5; i++) codes.Add((await client.SendAsync(Login($"203.0.113.{i + 1}"))).StatusCode);
        Assert.Contains(HttpStatusCode.TooManyRequests, codes); // a new X-Forwarded-For each time does not escape the limit
    }

    private static HttpRequestMessage Login(string clientIp) =>
        new(HttpMethod.Post, "/api/v1/auth/login")
        {
            Content = JsonContent.Create(new { email = $"nobody-{Guid.NewGuid():N}@example.test", password = "wrong-password-123" }),
            Headers = { { "X-Forwarded-For", clientIp } }
        };

    private static HttpRequestMessage Forgot(string clientIp) =>
        new(HttpMethod.Post, "/api/v1/auth/forgot-password")
        {
            Content = JsonContent.Create(new { email = $"nobody-{Guid.NewGuid():N}@example.test" }),
            Headers = { { "X-Forwarded-For", clientIp } }
        };

    [Fact]
    public async Task One_client_using_up_the_sign_in_limit_does_not_lock_out_another()
    {
        await using var factory = Factory(("RateLimit:AuthPerMinute", "3"));
        var client = factory.CreateClient();
        var attacker = $"203.0.113.{Random.Shared.Next(1, 250)}";
        var codes = new List<HttpStatusCode>();
        for (var i = 0; i < 5; i++) codes.Add((await client.SendAsync(Login(attacker))).StatusCode);
        Assert.Contains(HttpStatusCode.TooManyRequests, codes);

        var other = await client.SendAsync(Login("198.51.100.7"));
        Assert.Equal(HttpStatusCode.Unauthorized, other.StatusCode);
    }

    [Fact]
    public async Task Forgot_password_traffic_does_not_use_the_sign_in_limit()
    {
        await using var factory = Factory(("RateLimit:AuthPerMinute", "3"), ("RateLimit:RecoveryPerMinute", "3"));
        var client = factory.CreateClient();
        var ip = $"192.0.2.{Random.Shared.Next(1, 250)}";
        var codes = new List<HttpStatusCode>();
        for (var i = 0; i < 6; i++) codes.Add((await client.SendAsync(Forgot(ip))).StatusCode);
        Assert.Contains(HttpStatusCode.TooManyRequests, codes); // forgot-password has its own limit

        Assert.Equal(HttpStatusCode.Unauthorized, (await client.SendAsync(Login(ip))).StatusCode);
    }
}
