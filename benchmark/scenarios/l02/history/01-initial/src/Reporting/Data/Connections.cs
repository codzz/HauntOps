namespace Reporting.Data;

public interface IConnection : IDisposable
{
    IEnumerable<string> Query(string sql);
}

public interface IConnectionPool
{
    IConnection Open();
}
