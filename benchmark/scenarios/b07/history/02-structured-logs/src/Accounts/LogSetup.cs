using System.Text.Json;

namespace Accounts;

public static class LogSetup
{
    // Structured output, one JSON object per line.
    public static string Format(string level, string message) =>
        JsonSerializer.Serialize(new { timestamp = DateTime.UtcNow, level, message });
}
