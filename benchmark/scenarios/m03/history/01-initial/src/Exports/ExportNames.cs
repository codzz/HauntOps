namespace Exports;

public static class ExportNames
{
    public static string For(string report, DateOnly day) => $"exports/{report}-{day:yyyy-MM-dd}.csv";
}
