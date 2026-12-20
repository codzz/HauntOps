using System.Globalization;
using Delivery;
using Xunit;

public class DeliveryWindowTests
{
    private static readonly DateOnly Ordered = new(2026, 11, 2);

    [Fact]
    public void Window_starts_and_ends_relative_to_the_order_date()
    {
        var window = DeliveryWindow.From(Ordered, 2, 5);
        Assert.Equal(new DateOnly(2026, 11, 4), window.Earliest);
        Assert.Equal(new DateOnly(2026, 11, 7), window.Latest);
    }

    [Fact]
    public void Window_contains_its_own_days() => Assert.True(DeliveryWindow.From(Ordered, 2, 5).Contains(new DateOnly(2026, 11, 6)));

    [Fact]
    public void Earliest_after_latest_is_rejected() => Assert.Throws<ArgumentException>(() => DeliveryWindow.From(Ordered, 6, 2));

    [Fact]
    public void Dates_from_us_clients_are_parsed() =>
        Assert.Equal(new DateOnly(2026, 11, 11), DeliveryDateParser.Parse("11/11/2026", CultureInfo.GetCultureInfo("en-US")));
}
