using System.Collections.Concurrent;
using HauntOps.Api.Email;

namespace HauntOps.Tests;

/// <summary>Stands in for SMTP in tests: keeps every message so tests can read the links in them.</summary>
public sealed class RecordingEmailSender : IEmailSender
{
    private readonly ConcurrentQueue<EmailMessage> _sent = new();
    private readonly ConcurrentDictionary<string, bool> _failing = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Makes sending to this address fail, as an SMTP outage would.</summary>
    public void FailFor(string address) => _failing[address] = true;

    /// <summary>Runs while a message is being sent (before it is recorded); throwing makes the send fail.</summary>
    public Func<EmailMessage, Task>? DuringSend { get; set; }

    public async Task SendAsync(EmailMessage message, CancellationToken ct)
    {
        if (_failing.ContainsKey(message.To)) throw new System.Net.Mail.SmtpException("Mail server unavailable (test).");
        if (DuringSend is { } hook) await hook(message);
        _sent.Enqueue(message);
    }

    public IReadOnlyList<EmailMessage> To(string address) =>
        _sent.Where(m => string.Equals(m.To, address, StringComparison.OrdinalIgnoreCase)).ToList();

    /// <summary>Waits until this address has this many messages. For emails sent in the background, after the request was answered.</summary>
    public async Task<IReadOnlyList<EmailMessage>> WaitForAsync(string address, int count = 1)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (To(address).Count < count)
        {
            if (DateTime.UtcNow > deadline) throw new TimeoutException($"Expected {count} email(s); got {To(address).Count}.");
            await Task.Delay(20);
        }
        return To(address);
    }

    /// <summary>The token from the link in the latest message to this address.</summary>
    public string? LatestToken(string address)
    {
        var body = To(address).LastOrDefault()?.Body;
        if (body is null) return null;
        var match = System.Text.RegularExpressions.Regex.Match(body, "#token=([A-Za-z0-9_\\-%]+)");
        return match.Success ? Uri.UnescapeDataString(match.Groups[1].Value) : null;
    }
}
