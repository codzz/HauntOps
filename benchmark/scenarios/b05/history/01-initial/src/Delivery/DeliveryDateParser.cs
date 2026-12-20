using System.Globalization;

namespace Delivery;

public static class DeliveryDateParser
{
    // Clients send dates as day/month/year.
    public static DateOnly Parse(string value, CultureInfo requestCulture) =>
        DateOnly.ParseExact(value.Trim(), "dd/MM/yyyy", CultureInfo.InvariantCulture);
}
