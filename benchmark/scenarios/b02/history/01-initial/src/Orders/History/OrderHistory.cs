namespace Orders.History;

public sealed record Page<T>(IReadOnlyList<T> Items, int Number, int TotalPages);

public sealed class OrderHistory(IReadOnlyList<string> orderIds)
{
    public Page<string> Page(int number, int size)
    {
        if (number < 1 || size < 1) throw new ArgumentOutOfRangeException(nameof(number), "Pages start at 1.");
        var totalPages = (orderIds.Count + size - 1) / size;
        var start = (number - 1) * size;
        var count = Math.Clamp(orderIds.Count - start, 0, size);
        var items = orderIds.Skip(start).Take(count).ToList();
        return new Page<string>(items, number, totalPages);
    }
}
