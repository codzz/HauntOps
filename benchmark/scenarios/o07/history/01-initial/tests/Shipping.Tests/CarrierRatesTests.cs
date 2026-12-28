using Shipping;
using Xunit;

public class CarrierRatesTests
{
    [Fact]
    public void Reads_the_carrier_prices()
    {
        var rate = Assert.Single(CarrierRates.Read("[{\"service\":\"standard\",\"price\":4.5}]"));
        Assert.Equal("standard", rate.Service);
        Assert.Equal(4.5m, rate.Price);
    }
}
