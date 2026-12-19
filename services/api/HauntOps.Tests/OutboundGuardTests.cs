using System.Net;
using System.Net.Sockets;
using HauntOps.Api.Security;
using Microsoft.Extensions.Configuration;

namespace HauntOps.Tests;

/// <summary>User-entered hosts are reached only over HTTPS and never on private addresses unless the installation allows it.</summary>
public class OutboundGuardTests
{
    private static OutboundGuard Guard(bool allowPrivate = false) => new(new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?> { ["HAUNTOPS_ALLOW_PRIVATE_HOSTS"] = allowPrivate ? "true" : null })
        .Build());

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("10.1.2.3")]
    [InlineData("172.16.0.1")]
    [InlineData("192.168.1.1")]
    [InlineData("169.254.169.254")]
    [InlineData("0.0.0.0")]
    [InlineData("::1")]
    [InlineData("fc00::1")]
    [InlineData("fe80::1")]
    [InlineData("::ffff:10.0.0.1")]
    public void Loopback_private_link_local_and_unspecified_are_private(string address) =>
        Assert.True(OutboundGuard.IsPrivate(IPAddress.Parse(address)));

    [Theory]
    [InlineData("8.8.8.8")]
    [InlineData("140.82.112.3")]
    [InlineData("2606:4700:4700::1111")]
    public void Public_addresses_are_not_private(string address) =>
        Assert.False(OutboundGuard.IsPrivate(IPAddress.Parse(address)));

    [Fact]
    public async Task Https_ip_literals_on_public_addresses_pass() =>
        Assert.Null(await Guard().CheckAsync(new Uri("https://8.8.8.8/group/project"), CancellationToken.None));

    [Fact]
    public async Task Http_is_refused() =>
        Assert.Contains("HTTPS", await Guard().CheckAsync(new Uri("http://8.8.8.8/x"), CancellationToken.None));

    [Theory]
    [InlineData("https://127.0.0.1/g/p")]
    [InlineData("https://10.0.0.5/g/p")]
    [InlineData("https://localhost/g/p")]
    public async Task Private_hosts_are_refused_with_the_switch_named(string url) =>
        Assert.Contains("HAUNTOPS_ALLOW_PRIVATE_HOSTS", await Guard().CheckAsync(new Uri(url), CancellationToken.None));

    [Fact]
    public async Task Private_hosts_pass_when_allowed() =>
        Assert.Null(await Guard(allowPrivate: true).CheckAsync(new Uri("https://127.0.0.1/g/p"), CancellationToken.None));

    [Fact]
    public async Task The_guarded_handler_refuses_to_connect_to_a_private_address()
    {
        using var http = new HttpClient(OutboundGuard.CreateGuardedHandler(allowPrivate: false));
        var ex = await Assert.ThrowsAnyAsync<HttpRequestException>(() => http.GetAsync("https://127.0.0.1:9/x"));
        Assert.Contains("HAUNTOPS_ALLOW_PRIVATE_HOSTS", ex.ToString());
    }

    [Fact]
    public async Task The_guarded_handler_connects_to_private_addresses_when_allowed()
    {
        using var http = new HttpClient(OutboundGuard.CreateGuardedHandler(allowPrivate: true));
        // Nothing listens on port 9: the attempt is made and fails to connect, rather than being refused by the guard.
        var ex = await Assert.ThrowsAnyAsync<HttpRequestException>(() => http.GetAsync("https://127.0.0.1:9/x"));
        Assert.DoesNotContain("HAUNTOPS_ALLOW_PRIVATE_HOSTS", ex.ToString());
    }

    [Fact]
    public async Task The_guarded_handler_tries_the_next_address_when_one_cannot_be_reached()
    {
        // Only IPv4 listens, and the name resolves to IPv6 first, as a dual-stack host does inside Docker.
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var server = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync();
            using var stream = client.GetStream();
            await stream.ReadAsync(new byte[4096]);
            await stream.WriteAsync("HTTP/1.1 204 No Content\r\nConnection: close\r\n\r\n"u8.ToArray());
        });
        using var http = new HttpClient(OutboundGuard.CreateGuardedHandler(allowPrivate: true,
            (_, _) => Task.FromResult(new[] { IPAddress.IPv6Loopback, IPAddress.Loopback })));

        using var response = await http.GetAsync($"http://dual-stack.example.test:{port}/x");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        await server;
    }
}
