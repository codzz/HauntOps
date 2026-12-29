namespace Baskets;

public interface IKeyValueStore
{
    void Set(string key, string value);
    string? Get(string key);
}

public sealed class BasketStore(IKeyValueStore store)
{
    public void Save(string customer, IEnumerable<string> skus) => store.Set($"basket:{customer}", string.Join(',', skus));

    public string[] Load(string customer) => store.Get($"basket:{customer}")?.Split(',', StringSplitOptions.RemoveEmptyEntries) ?? [];
}
