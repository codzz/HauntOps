namespace Reporting.Data;

public sealed class OrderStore(IConnectionPool pool)
{
    public string? Find(string id)
    {
        using var connection = pool.Open();
        return connection.Query("select id from orders").FirstOrDefault(row => row == id);
    }
}
