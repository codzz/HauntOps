namespace Addresses;

public sealed record Point(double Latitude, double Longitude);

public sealed class GeocodingException(string message) : Exception(message);

public interface IGeocodingApi
{
    (int Status, Point? Point) Lookup(string address);
}

public sealed class Geocoder(IGeocodingApi api)
{
    public Point Find(string address)
    {
        var (status, point) = api.Lookup(address);
        if (status == 429) throw new GeocodingException("geocoding provider answered 429 Too Many Requests");
        return point ?? throw new GeocodingException($"No location for the address ({status}).");
    }
}
