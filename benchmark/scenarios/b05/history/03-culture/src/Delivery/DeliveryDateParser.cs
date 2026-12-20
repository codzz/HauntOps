using System.Globalization;

namespace Delivery;

public static class DeliveryDateParser
{
    // Parse dates the way the customer's own locale writes them.
    public static DateOnly Parse(string value, CultureInfo requestCulture) =>
        DateOnly.Parse(value.Trim(), requestCulture);
}
