using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using HauntOps.Api.Incidents;
using HauntOps.Domain;
using HauntOps.Infrastructure.Security;

namespace HauntOps.Api.Ingestion;

/// <summary>One alert of a sender's notification. All text is untrusted.</summary>
public sealed record SenderAlert(
    bool Firing, string Fingerprint, string StartsAt, string? GeneratorUrl,
    IReadOnlyDictionary<string, string> Labels, IReadOnlyDictionary<string, string> Annotations);

/// <summary>
/// Reads the Alertmanager webhook payload (version 4). Grafana's webhook payload is a superset of the same "alerts"
/// array, so one parser serves both. Unknown fields are ignored: senders add fields between versions.
/// </summary>
public static class AlertPayload
{
    public const int MaxAlerts = 100;
    private const int MaxTitle = 300;
    private const int MaxDescription = 20000;

    public static (IReadOnlyList<SenderAlert>? Alerts, string? Error) Parse(byte[] body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.ValueKind != JsonValueKind.Object ||
                !doc.RootElement.TryGetProperty("alerts", out var alerts) || alerts.ValueKind != JsonValueKind.Array)
                return (null, "The body must be a JSON object with an \"alerts\" array.");
            if (alerts.GetArrayLength() is 0 or > MaxAlerts)
                return (null, $"\"alerts\" must hold 1 to {MaxAlerts} entries.");
            if (alerts.EnumerateArray().Any(a => a.ValueKind != JsonValueKind.Object))
                return (null, "Every entry of \"alerts\" must be an object.");
            return (alerts.EnumerateArray().Select(Read).ToList(), null);
        }
        catch (JsonException)
        {
            return (null, "The body is not valid JSON.");
        }
    }

    public static IncidentSeverity Severity(SenderAlert alert) =>
        alert.Labels.GetValueOrDefault("severity")?.Trim().ToLowerInvariant() switch
        {
            "critical" or "page" or "p1" => IncidentSeverity.Critical,
            "error" or "high" or "p2" => IncidentSeverity.High,
            "info" or "low" or "none" or "p4" => IncidentSeverity.Low,
            _ => IncidentSeverity.Medium
        };

    public static string? ServiceName(SenderAlert alert) =>
        new[] { "service", "job" }.Select(k => alert.Labels.GetValueOrDefault(k)?.Trim()).FirstOrDefault(v => !string.IsNullOrEmpty(v));

    /// <summary>Same alert and same start time give the same key; the alert firing again later gives a new one.</summary>
    public static string IdempotencyKey(string sender, SenderAlert alert)
    {
        var identity = alert.Fingerprint.Length > 0 ? alert.Fingerprint : Lines(alert.Labels);
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{identity}|{alert.StartsAt}"));
        return $"{sender}:{Convert.ToHexString(hash).ToLowerInvariant()}";
    }

    public static string Title(SenderAlert alert)
    {
        var text = new[] { alert.Annotations.GetValueOrDefault("summary"), alert.Labels.GetValueOrDefault("alertname") }
            .FirstOrDefault(v => IncidentTitle.Clean(v).Length > 0) ?? "Alert without a name";
        // Redact the whole text first, so a cut can never leave half a secret behind.
        return Cut(IncidentTitle.Clean(SecretRedactor.Redact(text)), MaxTitle);
    }

    public static string Description(SenderAlert alert, string? unknownService)
    {
        var parts = new List<string>();
        if (alert.Annotations.GetValueOrDefault("description")?.Trim() is { Length: > 0 } text) parts.Add(text);
        if (unknownService is not null) parts.Add($"Reported service (not registered in the project): {unknownService}");
        if (alert.Labels.Count > 0) parts.Add("Labels:\n" + Lines(alert.Labels));
        var others = alert.Annotations.Where(a => a.Key != "description").ToDictionary(a => a.Key, a => a.Value);
        if (others.Count > 0) parts.Add("Annotations:\n" + Lines(others));
        if (!string.IsNullOrWhiteSpace(alert.GeneratorUrl)) parts.Add($"Source: {alert.GeneratorUrl}");
        return parts.Count == 0 ? "(no description in the alert)" : Cut(SecretRedactor.Redact(string.Join("\n\n", parts)), MaxDescription);
    }

    public static DateTimeOffset? OccurredAt(SenderAlert alert) =>
        DateTimeOffset.TryParse(alert.StartsAt, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var at) &&
        at <= DateTimeOffset.UtcNow.AddDays(1) && at >= DateTimeOffset.UtcNow.AddYears(-10)
            ? at.ToUniversalTime()
            : null;

    private static SenderAlert Read(JsonElement a) => new(
        string.Equals(Text(a, "status"), "firing", StringComparison.OrdinalIgnoreCase),
        Text(a, "fingerprint") ?? "", Text(a, "startsAt") ?? "", Text(a, "generatorURL"), Map(a, "labels"), Map(a, "annotations"));

    private static string? Text(JsonElement a, string name) =>
        a.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? Clean(v.GetString()!) : null;

    private static Dictionary<string, string> Map(JsonElement a, string name) =>
        a.TryGetProperty(name, out var map) && map.ValueKind == JsonValueKind.Object
            ? map.EnumerateObject().Where(p => p.Value.ValueKind == JsonValueKind.String)
                .GroupBy(p => Clean(p.Name)).ToDictionary(g => g.Key, g => Clean(g.Last().Value.GetString()!))
            : [];

    // PostgreSQL text cannot hold NUL.
    private static string Clean(string value) => value.Replace("\0", "");

    private static string Lines(IReadOnlyDictionary<string, string> map) =>
        string.Join("\n", map.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => $"- {p.Key}: {p.Value}"));

    private static string Cut(string value, int max)
    {
        if (value.Length <= max) return value;
        // Never split a surrogate pair.
        return value[..(char.IsHighSurrogate(value[max - 1]) ? max - 1 : max)];
    }
}
