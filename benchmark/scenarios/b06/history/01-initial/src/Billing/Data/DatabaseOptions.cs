namespace Billing.Data;

public sealed record DatabaseOptions(string ConnectionName, int MaxPoolSize, int CommandTimeoutSeconds)
{
    public string ConnectionString(string host) =>
        $"Host={host};Database={ConnectionName};Maximum Pool Size={MaxPoolSize};Timeout={CommandTimeoutSeconds}";
}
