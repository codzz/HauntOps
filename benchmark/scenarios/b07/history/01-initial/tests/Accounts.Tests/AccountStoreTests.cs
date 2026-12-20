using Accounts.Data;
using Xunit;

public class AccountStoreTests
{
    private sealed class Queries(params Account[] accounts) : IAccountQueries
    {
        public Account? QuerySingle(Guid id) => accounts.FirstOrDefault(a => a.Id == id);
    }

    [Fact]
    public void Finds_an_existing_account()
    {
        var account = new Account(Guid.NewGuid(), "a@example.test");
        Assert.Equal(account, new AccountStore(new Queries(account)).Find(account.Id));
    }

    [Fact]
    public void Missing_account_is_an_error() => Assert.Throws<KeyNotFoundException>(() => new AccountStore(new Queries()).Find(Guid.NewGuid()));
}
