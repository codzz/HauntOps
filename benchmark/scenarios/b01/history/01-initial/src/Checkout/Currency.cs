namespace Checkout;

public sealed record Currency(string Code, int MinorUnits)
{
    public static readonly Currency Euro = new("EUR", 2);
    public static readonly Currency Yen = new("JPY", 0);

    public static Currency? Find(string? code) => code?.Trim().ToUpperInvariant() switch
    {
        "EUR" => Euro,
        "JPY" => Yen,
        _ => null,
    };
}
