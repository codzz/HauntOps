namespace Reporting.Data;

public sealed class OrderStore(IConnectionPool pool)
{
    // Returns null when the order does not exist; the page then shows a message.
    public string? Find(string id)
    {
        using var connection = pool.Open();
        return connection.Query("select id from orders").FirstOrDefault(row => row == id);
    }
}
