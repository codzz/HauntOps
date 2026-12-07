using System.Collections.Concurrent;
using HauntOps.Api.Email;

namespace HauntOps.Tests;

/// <summary>Stands in for SMTP in tests: keeps every message so tests can read the links in them.</summary>
public sealed class RecordingEmailSender : IEmailSender
{
    private readonly ConcurrentQueue<EmailMessage> _sent = new();

    public Task SendAsync(EmailMessage message, CancellationToken ct)
    {
        _sent.Enqueue(message);
        return Task.CompletedTask;
    }

    public IReadOnlyList<EmailMessage> To(string address) =>
        _sent.Where(m => string.Equals(m.To, address, StringComparison.OrdinalIgnoreCase)).ToList();

    /// <summary>The token from the link in the latest message to this address.</summary>
    public string? LatestToken(string address)
    {
        var body = To(address).LastOrDefault()?.Body;
        if (body is null) return null;
        var match = System.Text.RegularExpressions.Regex.Match(body, "#token=([A-Za-z0-9_\\-%]+)");
        return match.Success ? Uri.UnescapeDataString(match.Groups[1].Value) : null;
    }
}
