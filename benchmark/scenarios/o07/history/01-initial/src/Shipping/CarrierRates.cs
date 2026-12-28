using System.Text.Json;

namespace Shipping;

public static class CarrierRates
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

    public static IReadOnlyList<Rate> Read(string body) => JsonSerializer.Deserialize<List<Rate>>(body, Options) ?? [];
}
