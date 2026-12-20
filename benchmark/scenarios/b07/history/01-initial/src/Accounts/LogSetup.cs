namespace Accounts;

public static class LogSetup
{
    public static string Format(string level, string message) => $"{DateTime.UtcNow:O} {level} {message}";
}
