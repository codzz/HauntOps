using System.Collections.Concurrent;

namespace HauntOps.Api.Auth;

/// <summary>
/// Counts failed sign-ins per account, independent of the client address. Behind the bundled web proxy every browser
/// request arrives from the same address, so a per-address limit alone cannot stop guessing one account's password.
/// In memory: a restart clears it, which is acceptable for a single API instance.
/// </summary>
public sealed class LoginThrottle(int maxFailures, TimeSpan window, TimeProvider clock)
{
    private readonly ConcurrentDictionary<string, Entry> _failures = new(StringComparer.Ordinal);

    private sealed record Entry(int Count, DateTimeOffset WindowStart);

    /// <summary>Time until the account may try again, or null when it is not locked.</summary>
    public TimeSpan? RetryAfter(string email)
    {
        if (!_failures.TryGetValue(email, out var entry)) return null;
        var ends = entry.WindowStart + window;
        var now = clock.GetUtcNow();
        if (now >= ends)
        {
            _failures.TryRemove(new KeyValuePair<string, Entry>(email, entry));
            return null;
        }
        return entry.Count >= maxFailures ? ends - now : null;
    }

    public void Failed(string email)
    {
        var now = clock.GetUtcNow();
        _failures.AddOrUpdate(email, _ => new Entry(1, now),
            (_, e) => now >= e.WindowStart + window ? new Entry(1, now) : e with { Count = e.Count + 1 });
        // Bound memory: unknown emails also count, so drop expired entries when the table grows.
        if (_failures.Count > 10_000)
            foreach (var (key, e) in _failures)
                if (now >= e.WindowStart + window) _failures.TryRemove(key, out _);
    }

    public void Succeeded(string email) => _failures.TryRemove(email, out _);
}
