using System.Net;
using System.Net.Sockets;

namespace HauntOps.Api.Security;

/// <summary>
/// Checks a user-entered address (a self-hosted GitLab, GitHub Enterprise, Prometheus and the like) before anything is
/// sent to it: HTTPS only, and never a private, loopback, link-local or unspecified address unless the installation sets
/// HAUNTOPS_ALLOW_PRIVATE_HOSTS=true. The worker checks again before it connects, because DNS can change in between.
/// </summary>
public sealed class OutboundGuard(IConfiguration configuration)
{
    public const string Switch = "HAUNTOPS_ALLOW_PRIVATE_HOSTS";

    private bool AllowPrivate => string.Equals(configuration[Switch], "true", StringComparison.OrdinalIgnoreCase);

    /// <summary>Null when the address may be used; otherwise the reason, written for the person who entered it.</summary>
    public async Task<string?> CheckAsync(Uri url, CancellationToken ct)
    {
        if (url.Scheme != Uri.UriSchemeHttps) return "The address must use HTTPS.";
        if (AllowPrivate) return null;
        IPAddress[] addresses;
        try
        {
            addresses = IPAddress.TryParse(url.IdnHost, out var literal) ? [literal] : await Dns.GetHostAddressesAsync(url.IdnHost, ct);
        }
        catch (SocketException)
        {
            return $"The host {url.Host} could not be resolved.";
        }
        if (addresses.Length == 0) return $"The host {url.Host} could not be resolved.";
        return addresses.Any(IsPrivate)
            ? $"The host {url.Host} is on a private or local network address. If it is meant to be reachable from this installation, set {Switch}=true in .env."
            : null;
    }

    /// <summary>
    /// A handler that resolves each host itself when it connects, refuses private addresses (unless allowed) and connects to
    /// an address it checked, so DNS that changes after a check cannot send a request to the internal network. TLS still
    /// verifies the certificate against the host name.
    /// </summary>
    public static SocketsHttpHandler CreateGuardedHandler(bool allowPrivate,
        Func<string, CancellationToken, Task<IPAddress[]>>? resolve = null) => new()
    {
        AllowAutoRedirect = false,
        ConnectCallback = async (context, ct) =>
        {
            var host = context.DnsEndPoint.Host;
            var addresses = IPAddress.TryParse(host, out var literal) ? [literal] : await (resolve ?? Dns.GetHostAddressesAsync)(host, ct);
            if (addresses.Length == 0) throw new HttpRequestException($"The host {host} could not be resolved.");
            if (!allowPrivate && addresses.Any(IsPrivate))
                throw new HttpRequestException($"The host {host} resolved to a private or local network address, so it was not contacted. " +
                                               $"If it is meant to be reachable from this installation, set {Switch}=true in .env.");
            // A host can have addresses this network cannot route (IPv6 inside Docker), so try each one in turn.
            for (var i = 0; ; i++)
            {
                var socket = new Socket(addresses[i].AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                try
                {
                    await socket.ConnectAsync(new IPEndPoint(addresses[i], context.DnsEndPoint.Port), ct);
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch (SocketException) when (i < addresses.Length - 1)
                {
                    socket.Dispose();
                }
                catch
                {
                    socket.Dispose();
                    throw;
                }
            }
        }
    };

    public bool AllowsPrivate => AllowPrivate;

    public static bool IsPrivate(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (IPAddress.IsLoopback(address)) return true;
        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            var b = address.GetAddressBytes();
            return b[0] == 0 || b[0] == 10 || (b[0] == 172 && b[1] >= 16 && b[1] <= 31) || (b[0] == 192 && b[1] == 168)
                   || (b[0] == 169 && b[1] == 254) || (b[0] == 100 && b[1] >= 64 && b[1] <= 127) || b[0] >= 224;
        }
        if (address.Equals(IPAddress.IPv6None) || address.Equals(IPAddress.IPv6Any)) return true;
        var v6 = address.GetAddressBytes();
        return address.IsIPv6LinkLocal || address.IsIPv6SiteLocal || address.IsIPv6Multicast || (v6[0] & 0xFE) == 0xFC;
    }
}
