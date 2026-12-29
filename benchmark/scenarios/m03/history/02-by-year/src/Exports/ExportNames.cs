namespace Exports;

public static class ExportNames
{
    public static string For(string report, DateOnly day) => $"{day:yyyy}/{report}-{day:yyyy-MM-dd}.csv";
}
