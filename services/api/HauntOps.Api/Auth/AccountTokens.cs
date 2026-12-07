using System.Security.Cryptography;
using System.Text;
using HauntOps.Domain;
using HauntOps.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace HauntOps.Api.Auth;

/// <summary>Issues and redeems single-use account tokens (reset, invitation, email change).</summary>
public static class AccountTokens
{
    public static readonly TimeSpan ResetLifetime = TimeSpan.FromHours(1);
    public static readonly TimeSpan EmailChangeLifetime = TimeSpan.FromHours(24);
    public static readonly TimeSpan InvitationLifetime = TimeSpan.FromDays(7);

    /// <summary>Adds a token to the context (the caller saves) and returns it with the raw token for the link.</summary>
    public static (AccountToken Token, string Raw) Issue(HauntOpsDbContext db, AccountTokenPurpose purpose, Guid? userId,
        string email, string? payloadJson, TimeSpan lifetime, Guid? createdBy)
    {
        var raw = Base64Url(RandomNumberGenerator.GetBytes(32));
        var now = DateTimeOffset.UtcNow;
        var token = new AccountToken
        {
            Id = Guid.NewGuid(), Purpose = purpose, UserId = userId, Email = email, PayloadJson = payloadJson,
            TokenHash = Hash(raw), ExpiresAt = now + lifetime, CreatedByUserId = createdBy, CreatedAt = now
        };
        db.AccountTokens.Add(token);
        return (token, raw);
    }

    /// <summary>The token if it exists for this purpose, is unused, not revoked and not expired; marks it used (the caller saves).</summary>
    public static async Task<AccountToken?> RedeemAsync(HauntOpsDbContext db, AccountTokenPurpose purpose, string? raw, CancellationToken ct)
    {
        var token = await FindAsync(db, purpose, raw, ct);
        if (token is null) return null;
        // Claimed in one conditional UPDATE, so of two requests with the same link only one gets it.
        var now = DateTimeOffset.UtcNow;
        var claimed = await db.AccountTokens.Where(t => t.Id == token.Id && t.UsedAt == null && t.RevokedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.UsedAt, now), ct);
        if (claimed != 1) return null;
        token.UsedAt = now;
        db.Entry(token).Property(t => t.UsedAt).IsModified = false;
        return token;
    }

    /// <summary>Like RedeemAsync but leaves the token unused, for showing what a link is for before it is used.</summary>
    public static async Task<AccountToken?> FindAsync(HauntOpsDbContext db, AccountTokenPurpose purpose, string? raw, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(raw) || raw.Length > 100) return null;
        var hash = Hash(raw);
        var now = DateTimeOffset.UtcNow;
        return await db.AccountTokens.FirstOrDefaultAsync(t =>
            t.TokenHash == hash && t.Purpose == purpose && t.UsedAt == null && t.RevokedAt == null && t.ExpiresAt > now, ct);
    }

    /// <summary>Revokes a user's unused tokens of one purpose, for example older email-change links when a new one is issued.</summary>
    public static Task RevokePendingAsync(HauntOpsDbContext db, AccountTokenPurpose purpose, Guid userId, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        return db.AccountTokens.Where(t => t.UserId == userId && t.Purpose == purpose && t.UsedAt == null && t.RevokedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAt, now), ct);
    }

    private sealed record StampHolder(string Stamp);

    /// <summary>Payload that ties a token to the user's session stamp: a later password change, reset or sign-out everywhere voids it.</summary>
    public static string StampPayload(string sessionStamp) => System.Text.Json.JsonSerializer.Serialize(new StampHolder(sessionStamp));

    public static string? StampOf(AccountToken token)
    {
        if (token.PayloadJson is null) return null;
        try
        {
            return System.Text.Json.JsonSerializer.Deserialize<StampHolder>(token.PayloadJson)?.Stamp;
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }
    }

    public static string Hash(string raw) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(raw)));

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}

/// <summary>Links in emails and for administrators to pass on. The token goes in the fragment, so it never reaches server logs.</summary>
public static class AccountLinks
{
    public static string? Build(string? publicUrl, string path, string rawToken)
    {
        if (string.IsNullOrWhiteSpace(publicUrl)) return null;
        return $"{publicUrl.TrimEnd('/')}{path}#token={Uri.EscapeDataString(rawToken)}";
    }
}
