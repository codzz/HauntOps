namespace Reporting.Data;

public sealed class ReportReader(IConnectionPool pool)
{
    // Rows are read one at a time, so a large report no longer has to fit in memory.
    public IEnumerable<string> Rows(string report)
    {
        var connection = pool.Open();
        return connection.Query($"select * from {report}");
    }
}
