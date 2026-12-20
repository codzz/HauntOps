namespace Accounts.Data;

public sealed record Account(Guid Id, string Email);

public interface IAccountQueries
{
    Account? QuerySingle(Guid id);
}

public sealed class AccountStore(IAccountQueries queries)
{
    public Account Find(Guid id) => queries.QuerySingle(id) ?? throw new KeyNotFoundException($"No account {id}.");
}
