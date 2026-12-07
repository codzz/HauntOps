using HauntOps.Api.Auth;
using HauntOps.Domain;

namespace HauntOps.Tests;

/// <summary>Single-use account tokens behind reset, invitation and email-change links. Test values only.</summary>
[Collection("postgres")]
public class AccountTokenTests(PostgresFixture fixture)
{
    private async Task<(AccountToken Token, string Raw)> IssueAsync(AccountTokenPurpose purpose, TimeSpan lifetime)
    {
        await using var db = fixture.CreateDbContext();
        var issued = AccountTokens.Issue(db, purpose, null, $"t-{Guid.NewGuid():N}@example.test", null, lifetime, null);
        await db.SaveChangesAsync();
        return issued;
    }

    private async Task<AccountToken?> RedeemAsync(AccountTokenPurpose purpose, string raw)
    {
        await using var db = fixture.CreateDbContext();
        var token = await AccountTokens.RedeemAsync(db, purpose, raw, CancellationToken.None);
        await db.SaveChangesAsync();
        return token;
    }

    [Fact]
    public async Task A_token_redeems_once()
    {
        var (issued, raw) = await IssueAsync(AccountTokenPurpose.PasswordReset, TimeSpan.FromHours(1));
        var first = await RedeemAsync(AccountTokenPurpose.PasswordReset, raw);
        Assert.Equal(issued.Id, first?.Id);
        Assert.Null(await RedeemAsync(AccountTokenPurpose.PasswordReset, raw));
    }

    [Fact]
    public async Task An_expired_token_does_not_redeem()
    {
        var (_, raw) = await IssueAsync(AccountTokenPurpose.PasswordReset, TimeSpan.FromSeconds(-1));
        Assert.Null(await RedeemAsync(AccountTokenPurpose.PasswordReset, raw));
    }

    [Fact]
    public async Task A_token_does_not_redeem_for_another_purpose()
    {
        var (_, raw) = await IssueAsync(AccountTokenPurpose.Invitation, TimeSpan.FromDays(7));
        Assert.Null(await RedeemAsync(AccountTokenPurpose.PasswordReset, raw));
        Assert.NotNull(await RedeemAsync(AccountTokenPurpose.Invitation, raw));
    }

    [Fact]
    public async Task Only_a_hash_of_the_token_is_stored()
    {
        var (issued, raw) = await IssueAsync(AccountTokenPurpose.EmailChange, TimeSpan.FromDays(1));
        Assert.NotEqual(raw, issued.TokenHash);
        Assert.DoesNotContain(raw, issued.TokenHash);
        Assert.True(raw.Length >= 43); // 32 random bytes, base64url
    }

    [Fact]
    public async Task Unknown_or_malformed_tokens_do_not_redeem()
    {
        Assert.Null(await RedeemAsync(AccountTokenPurpose.PasswordReset, "not-a-real-token"));
        Assert.Null(await RedeemAsync(AccountTokenPurpose.PasswordReset, ""));
    }

    [Fact]
    public void Links_need_a_public_address()
    {
        Assert.Null(AccountLinks.Build(null, "/reset-password", "abc"));
        Assert.Equal("https://ops.example.test/reset-password#token=abc",
            AccountLinks.Build("https://ops.example.test/", "/reset-password", "abc"));
    }
}
