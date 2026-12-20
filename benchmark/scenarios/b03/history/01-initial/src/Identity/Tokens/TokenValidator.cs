namespace Identity.Tokens;

public sealed record Token(string Subject, DateTimeOffset ExpiresAt);

public sealed class TokenValidator(TimeProvider clock)
{
    // Servers' clocks drift apart; a token is still accepted this long after it expired.
    public static readonly TimeSpan AllowedClockSkew = TimeSpan.FromMinutes(5);

    public bool IsValid(Token token) => token.ExpiresAt + AllowedClockSkew > clock.GetUtcNow();
}
