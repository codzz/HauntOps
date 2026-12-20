namespace Delivery;

public sealed record DeliveryWindow(DateOnly Earliest, DateOnly Latest)
{
    public static DeliveryWindow From(DateOnly ordered, int minDays, int maxDays)
    {
        if (minDays > maxDays) throw new ArgumentException("The earliest day must come before the latest.");
        return new(ordered.AddDays(minDays), ordered.AddDays(maxDays));
    }

    public int LengthInDays => Latest.DayNumber - Earliest.DayNumber + 1;

    public bool Contains(DateOnly day) => day >= Earliest && day <= Latest;
}
