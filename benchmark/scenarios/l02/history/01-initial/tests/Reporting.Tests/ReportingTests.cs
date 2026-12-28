using Reporting.Data;
using Xunit;

public class ReportingTests
{
    private sealed class Pool(params string[] rows) : IConnectionPool, IConnection
    {
        public IConnection Open() => this;
        public IEnumerable<string> Query(string sql) => rows;
        public void Dispose() { }
    }

    [Fact]
    public void Finds_an_order() => Assert.Equal("o-1", new OrderStore(new Pool("o-1", "o-2")).Find("o-1"));

    [Fact]
    public void Reads_every_report_row() => Assert.Equal(["a", "b"], new ReportReader(new Pool("a", "b")).Rows("sales"));
}
