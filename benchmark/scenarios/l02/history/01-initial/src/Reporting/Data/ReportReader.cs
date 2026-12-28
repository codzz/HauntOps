namespace Reporting.Data;

public sealed class ReportReader(IConnectionPool pool)
{
    public IEnumerable<string> Rows(string report)
    {
        using var connection = pool.Open();
        return connection.Query($"select * from {report}").ToList();
    }
}
