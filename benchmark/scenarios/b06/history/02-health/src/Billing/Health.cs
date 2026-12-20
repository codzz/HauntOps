namespace Billing;

public static class Health
{
    public const string Path = "/health";

    public static object Report(bool databaseReachable) => new { status = databaseReachable ? "ok" : "degraded" };
}
