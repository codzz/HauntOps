namespace OrderService.Mapping;

public static class ShippingRegions
{
    public static string ForCountry(string country) => country switch
    {
        "PT" or "ES" or "FR" or "DE" => "eu",
        "US" or "CA" => "na",
        _ => "international"
    };
}