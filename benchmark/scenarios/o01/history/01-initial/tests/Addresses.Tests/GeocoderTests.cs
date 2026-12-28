using Addresses;
using Xunit;

public class GeocoderTests
{
    private sealed class Api(int status, Point? point) : IGeocodingApi
    {
        public (int Status, Point? Point) Lookup(string address) => (status, point);
    }

    [Fact]
    public void Returns_the_location() =>
        Assert.Equal(new Point(1, 2), new Geocoder(new Api(200, new Point(1, 2))).Find("1 Test Street"));

    [Fact]
    public void An_unknown_address_is_an_error() =>
        Assert.Throws<GeocodingException>(() => new Geocoder(new Api(404, null)).Find("nowhere"));

    [Fact]
    public void The_formatted_address_has_both_parts()
    {
        var text = AddressFormatter.Format("1 Test Street", "Testville");
        Assert.Contains("1 Test Street", text);
        Assert.Contains("Testville", text);
    }
}
