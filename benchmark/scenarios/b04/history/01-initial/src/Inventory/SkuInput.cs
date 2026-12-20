namespace Inventory;

public static class SkuInput
{
    // SKUs are stored in upper case.
    public static string Normalise(string raw) => raw.Trim().ToUpperInvariant();
}
