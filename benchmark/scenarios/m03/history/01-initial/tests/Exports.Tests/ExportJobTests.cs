using Exports;
using Xunit;

public class ExportJobTests
{
    private sealed class Storage : IObjectStorage
    {
        public Dictionary<string, string> Files { get; } = [];
        public void Put(string key, string body) => Files[key] = body;
    }

    [Fact]
    public void An_export_is_stored_under_its_name()
    {
        var storage = new Storage();
        var key = new ExportJob(new ExportStore(storage)).Run("sales", new DateOnly(2026, 1, 2), "a;b");
        Assert.EndsWith("sales-2026-01-02.csv", key);
        Assert.Equal("a;b", storage.Files[key]);
    }
}
