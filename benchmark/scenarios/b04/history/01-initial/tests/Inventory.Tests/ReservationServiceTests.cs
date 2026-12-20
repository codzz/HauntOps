using Inventory;
using Xunit;

public class ReservationServiceTests
{
    private static ReservationService Service() =>
        new(new StockLedger(new Dictionary<string, int> { ["AB-100"] = 5, ["CD-200"] = 1 }));

    [Fact]
    public void Reserving_reduces_stock() => Assert.Equal(3, Service().Reserve("AB-100", 2));

    [Fact]
    public void Sku_case_and_spacing_from_clients_do_not_matter() => Assert.Equal(4, Service().Reserve(" ab-100 ", 1));

    [Fact]
    public void Reserving_more_than_on_hand_fails() =>
        Assert.Throws<InvalidOperationException>(() => Service().Reserve("CD-200", 2));
}
