using System.Text;

namespace Orders.History;

public static class OrderExport
{
    public static string ToCsv(IEnumerable<string> orderIds)
    {
        var csv = new StringBuilder("order_id\n");
        foreach (var id in orderIds) csv.Append(id).Append('\n');
        return csv.ToString();
    }
}
