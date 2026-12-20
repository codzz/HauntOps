namespace Inventory;

public static class SkuInput
{
    // SKUs are case-insensitive; normalise them once, at the API edge.
    public static string Normalise(string raw) => raw.Trim().ToLowerInvariant();
}
