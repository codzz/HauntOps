using System.Security.Claims;
using System.Security.Cryptography;
using HauntOps.Api.Approvals;
using HauntOps.Api.Ingestion;
using HauntOps.Domain;
using HauntOps.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace HauntOps.Api.Auth;

public record CreateApiKeyRequest(string? Name, string? Scope, int? ExpiresInDays);
public record ApiKeyDto(Guid Id, string Name, string Prefix, string Scope, DateTimeOffset CreatedAt, DateTimeOffset? LastUsedAt, DateTimeOffset? ExpiresAt);
public record CreatedApiKey(ApiKeyDto Key, string Token);

/// <summary>Each user's own API keys. Managed in a signed-in session only (a key cannot create or see keys).</summary>
public static class ApiKeyEndpoints
{
    public const int MaxActiveKeys = 20;
    public const int MaxExpiryDays = 365;

    public static void MapApiKeyEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/v1/account/api-keys").RequireAuthorization();

        group.MapGet("", async (ClaimsPrincipal principal, HauntOpsDbContext db, CancellationToken ct) =>
        {
            var userId = principal.GetUserId();
            var now = DateTimeOffset.UtcNow;
            var keys = await Active(db, userId, now).OrderByDescending(k => k.CreatedAt).ToListAsync(ct);
            return Results.Ok(keys.Select(ToDto));
        });

        group.MapPost("", async (CreateApiKeyRequest request, ClaimsPrincipal principal, HauntOpsDbContext db, CancellationToken ct) =>
        {
            var name = request.Name?.Trim() ?? "";
            var scope = request.Scope?.Trim().ToLowerInvariant();
            var errors = new Dictionary<string, string[]>();
            if (name.Length is 0 or > 100) errors["name"] = ["Enter a name of at most 100 characters."];
            if (scope is not (ApiKeyScopes.Read or ApiKeyScopes.Write)) errors["scope"] = ["Choose read or write."];
            if (request.ExpiresInDays is < 1 or > MaxExpiryDays) errors["expiresInDays"] = [$"Choose from 1 to {MaxExpiryDays} days, or no expiry."];
            if (errors.Count > 0) return Results.ValidationProblem(errors);

            var userId = principal.GetUserId();
            var now = DateTimeOffset.UtcNow;
            if (await Active(db, userId, now).CountAsync(ct) >= MaxActiveKeys)
                return Results.Problem($"You have {MaxActiveKeys} keys. Revoke one you no longer use first.", statusCode: StatusCodes.Status409Conflict);

            var token = ApiKeyAuthentication.TokenPrefix + Base64Url(RandomNumberGenerator.GetBytes(32));
            var key = new ApiKey
            {
                Id = Guid.NewGuid(), UserId = userId, Name = name, Scope = scope!, Prefix = token[4..12], TokenHash = IngestionCredentials.Hash(token),
                CreatedAt = now, ExpiresAt = request.ExpiresInDays is { } days ? now.AddDays(days) : null
            };
            db.ApiKeys.Add(key);
            Audit.Record(db, principal, null, "api_key.created", "api_key", key.Id, new { key.Name, key.Scope, key.Prefix, key.ExpiresAt });
            await db.SaveChangesAsync(ct);
            return Results.Created($"/api/v1/account/api-keys/{key.Id}", new CreatedApiKey(ToDto(key), token));
        }).RequireRateLimiting("actions");

        group.MapDelete("/{id:guid}", async (Guid id, ClaimsPrincipal principal, HauntOpsDbContext db, CancellationToken ct) =>
        {
            var userId = principal.GetUserId();
            var key = await db.ApiKeys.FirstOrDefaultAsync(k => k.Id == id && k.UserId == userId && k.RevokedAt == null, ct);
            if (key is null) return Results.NotFound();
            key.RevokedAt = DateTimeOffset.UtcNow;
            Audit.Record(db, principal, null, "api_key.revoked", "api_key", key.Id, new { key.Name, key.Prefix });
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        }).RequireRateLimiting("actions");
    }

    /// <summary>
    /// Revokes every key of a user. Called wherever all of a user's sessions are ended (password change or reset, sign out
    /// everywhere, turning on two-step sign-in), so a key made with a stolen session does not outlive the clean-up.
    /// </summary>
    public static Task<int> RevokeAllAsync(HauntOpsDbContext db, Guid userId, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        return db.ApiKeys.Where(k => k.UserId == userId && k.RevokedAt == null).ExecuteUpdateAsync(s => s.SetProperty(k => k.RevokedAt, now), ct);
    }

    private static IQueryable<ApiKey> Active(HauntOpsDbContext db, Guid userId, DateTimeOffset now) =>
        db.ApiKeys.Where(k => k.UserId == userId && k.RevokedAt == null && (k.ExpiresAt == null || k.ExpiresAt > now));

    private static ApiKeyDto ToDto(ApiKey k) => new(k.Id, k.Name, k.Prefix, k.Scope, k.CreatedAt, k.LastUsedAt, k.ExpiresAt);

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
