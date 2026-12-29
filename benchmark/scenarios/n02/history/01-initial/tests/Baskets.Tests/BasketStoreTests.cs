using Baskets;
using Xunit;

public class BasketStoreTests
{
    private sealed class Memory : IKeyValueStore
    {
        private readonly Dictionary<string, string> values = [];
        public void Set(string key, string value) => values[key] = value;
        public string? Get(string key) => values.GetValueOrDefault(key);
    }

    [Fact]
    public void A_saved_basket_can_be_read()
    {
        var baskets = new BasketStore(new Memory());
        baskets.Save("c-1", ["A", "B"]);
        Assert.Equal(["A", "B"], baskets.Load("c-1"));
    }

    [Fact]
    public void An_unknown_customer_has_an_empty_basket() => Assert.Empty(new BasketStore(new Memory()).Load("c-2"));
}
