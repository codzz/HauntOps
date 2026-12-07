using System.Text;
using HauntOps.Api.Auth;

namespace HauntOps.Tests;

/// <summary>RFC 6238 (SHA-1) test vectors, shortened to 6 digits, and the verification window.</summary>
public class TotpTests
{
    private static readonly byte[] Rfc6238Secret = Encoding.ASCII.GetBytes("12345678901234567890");

    [Theory]
    [InlineData(59L, "287082")]
    [InlineData(1111111109L, "081804")]
    [InlineData(1111111111L, "050471")]
    [InlineData(1234567890L, "005924")]
    [InlineData(2000000000L, "279037")]
    [InlineData(20000000000L, "353130")]
    public void Codes_match_the_rfc_6238_vectors(long unixSeconds, string expected) =>
        Assert.Equal(expected, Totp.Compute(Rfc6238Secret, unixSeconds / 30));

    [Fact]
    public void A_code_from_the_step_before_or_after_is_accepted_and_returns_its_step()
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(1_700_000_000);
        var step = now.ToUnixTimeSeconds() / 30;
        Assert.Equal(step - 1, Totp.Verify(Rfc6238Secret, Totp.Compute(Rfc6238Secret, step - 1), now, 0));
        Assert.Equal(step + 1, Totp.Verify(Rfc6238Secret, Totp.Compute(Rfc6238Secret, step + 1), now, 0));
        Assert.Null(Totp.Verify(Rfc6238Secret, Totp.Compute(Rfc6238Secret, step + 2), now, 0));
    }

    [Fact]
    public void A_code_at_or_before_the_last_used_step_is_refused()
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(1_700_000_000);
        var step = now.ToUnixTimeSeconds() / 30;
        Assert.Null(Totp.Verify(Rfc6238Secret, Totp.Compute(Rfc6238Secret, step), now, step));
    }

    [Theory]
    [InlineData("")]
    [InlineData("12345")]
    [InlineData("1234567")]
    [InlineData("abcdef")]
    public void Malformed_codes_are_refused(string code) =>
        Assert.Null(Totp.Verify(Rfc6238Secret, code, DateTimeOffset.UtcNow, 0));

    [Fact]
    public void Base32_round_trips_and_ignores_spaces_and_case()
    {
        var bytes = Enumerable.Range(0, 20).Select(i => (byte)(i * 13)).ToArray();
        var text = Totp.ToBase32(bytes);
        Assert.Equal(bytes, Totp.FromBase32(text));
        Assert.Equal(bytes, Totp.FromBase32(string.Join(' ', text.ToLowerInvariant().Chunk(4).Select(c => new string(c)))));
    }
}
