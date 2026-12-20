using Orders.History;
using Xunit;

public class OrderHistoryTests
{
    private static readonly OrderHistory History = new(Enumerable.Range(1, 10).Select(i => $"o-{i}").ToList());

    [Fact]
    public void First_page_is_full()
    {
        var page = History.Page(1, 4);
        Assert.Equal(["o-1", "o-2", "o-3", "o-4"], page.Items);
        Assert.Equal(3, page.TotalPages);
    }

    [Fact]
    public void Last_page_holds_the_remainder()
    {
        Assert.Equal(["o-9", "o-10"], History.Page(3, 4).Items);
    }
}
