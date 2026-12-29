namespace Exports;

public interface IObjectStorage
{
    void Put(string key, string body);
}

public sealed class ExportStore(IObjectStorage storage)
{
    // An existing export with the same key is replaced.
    public void Save(string key, string body) => storage.Put(key, body);
}

public sealed class ExportJob(ExportStore store)
{
    public string Run(string report, DateOnly day, string body)
    {
        var key = ExportNames.For(report, day);
        store.Save(key, body);
        return key;
    }
}
