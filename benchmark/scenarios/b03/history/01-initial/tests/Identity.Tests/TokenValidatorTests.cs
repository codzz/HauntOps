using Identity.Tokens;
using Xunit;

public class TokenValidatorTests
{
    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private static readonly DateTimeOffset Now = new(2026, 11, 1, 12, 0, 0, TimeSpan.Zero);
    private readonly TokenValidator _validator = new(new FixedClock(Now));

    [Fact]
    public void A_token_in_date_is_valid() => Assert.True(_validator.IsValid(new("u-1", Now.AddMinutes(10))));

    [Fact]
    public void A_token_that_expired_long_ago_is_rejected() => Assert.False(_validator.IsValid(new("u-1", Now.AddHours(-1))));

    [Fact]
    public void Small_clock_differences_between_servers_are_tolerated() =>
        Assert.True(_validator.IsValid(new("u-1", Now.AddSeconds(-40))));
}
