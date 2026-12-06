using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using HauntOps.Api.Approvals;
using HauntOps.Api.Auth;
using HauntOps.Domain;
using HauntOps.Infrastructure.Persistence;
using HauntOps.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;

namespace HauntOps.Api.Ingestion;

public record CreateTokenRequest(string? Name);
public record TokenDto(Guid Id, string Name, string Prefix, DateTimeOffset CreatedAt, DateTimeOffset? LastUsedAt, DateTimeOffset? RevokedAt);
public record CreatedTokenDto(TokenDto Token, string Value);
public record WebhookSecretDto(bool Configured, string? Hint, DateTimeOffset? CreatedAt, DateTimeOffset? LastUsedAt, string Url);
public record CreatedWebhookSecretDto(WebhookSecretDto Secret, string Value);

/// <summary>
/// Credentials that let other systems send data to a project: log ingestion tokens (hashed) and the alert webhook
/// signing secret (encrypted, because HMAC verification needs it). Both are shown once, when created. Owners only.
/// </summary>
public static class IngestionCredentials
{
    public const string TokenPrefix = "hops_";

    public static string Hash(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token))).ToLowerInvariant();

    public static string NewSecret(string prefix) =>
        prefix + Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static string WebhookAssociatedData(Guid projectId) => $"webhook:{projectId}";

    /// <summary>
    /// The project a bearer token grants log ingestion to, or null. Tokens are compared by hash; a revoked token, or
    /// a token of another project, never matches.
    /// </summary>
    public static async Task<ApiToken?> FindTokenAsync(HauntOpsDbContext db, HttpRequest http, Guid projectId, CancellationToken ct)
    {
        var header = http.Headers.Authorization.ToString();
        if (!header.StartsWith("Bearer " + TokenPrefix, StringComparison.Ordinal)) return null;
        var hash = Hash(header["Bearer ".Length..].Trim());
        var token = await db.ApiTokens.FirstOrDefaultAsync(t => t.TokenHash == hash && t.ProjectId == projectId && t.RevokedAt == null, ct);
        if (token is not null && (token.LastUsedAt is null || token.LastUsedAt < DateTimeOffset.UtcNow.AddMinutes(-1)))
        {
            token.LastUsedAt = DateTimeOffset.UtcNow; // at most once a minute, so busy senders do not write on every batch
            await db.SaveChangesAsync(ct);
        }
        return token;
    }

    public static bool HasBearerToken(HttpRequest http) =>
        http.Headers.Authorization.ToString().StartsWith("Bearer ", StringComparison.Ordinal);

    public static void MapIngestionCredentialEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/v1/projects/{id:guid}").RequireAuthorization();

        group.MapGet("/tokens", async (Guid id, ClaimsPrincipal principal, HauntOpsDbContext db, CancellationToken ct) =>
        {
            if (await RoleOf(db, id, principal.GetUserId(), ct) is not ProjectRole.Owner and var role)
                return role is null ? Results.NotFound() : Forbidden();
            var tokens = await db.ApiTokens.Where(t => t.ProjectId == id).OrderByDescending(t => t.CreatedAt).ToListAsync(ct);
            return Results.Ok(tokens.Select(ToDto));
        });

        group.MapPost("/tokens", async (Guid id, CreateTokenRequest request, ClaimsPrincipal principal, HauntOpsDbContext db, CancellationToken ct) =>
        {
            var userId = principal.GetUserId();
            if (await RoleOf(db, id, userId, ct) is not ProjectRole.Owner and var role)
                return role is null ? Results.NotFound() : Forbidden();
            var name = request.Name?.Trim();
            if (string.IsNullOrEmpty(name) || name.Length > 100)
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["name"] = ["Name is required (at most 100 characters)."] });
            if (await db.ApiTokens.CountAsync(t => t.ProjectId == id && t.RevokedAt == null, ct) >= 20)
                return Results.Problem("A project can have at most 20 active tokens. Revoke one first.", statusCode: StatusCodes.Status409Conflict);
            var value = NewSecret(TokenPrefix);
            var token = new ApiToken
            {
                Id = Guid.NewGuid(), ProjectId = id, Name = name, Prefix = value[..(TokenPrefix.Length + 6)], TokenHash = Hash(value),
                CreatedBy = userId, CreatedAt = DateTimeOffset.UtcNow
            };
            db.ApiTokens.Add(token);
            Audit.Record(db, principal, id, "token.created", "api_token", token.Id, new { token.Name, token.Prefix });
            await db.SaveChangesAsync(ct);
            return Results.Created($"/api/v1/projects/{id}/tokens/{token.Id}", new CreatedTokenDto(ToDto(token), value));
        }).RequireRateLimiting("actions");

        group.MapDelete("/tokens/{tokenId:guid}", async (Guid id, Guid tokenId, ClaimsPrincipal principal, HauntOpsDbContext db, CancellationToken ct) =>
        {
            if (await RoleOf(db, id, principal.GetUserId(), ct) is not ProjectRole.Owner and var role)
                return role is null ? Results.NotFound() : Forbidden();
            var token = await db.ApiTokens.FirstOrDefaultAsync(t => t.Id == tokenId && t.ProjectId == id, ct);
            if (token is null) return Results.NotFound();
            token.RevokedAt ??= DateTimeOffset.UtcNow;
            Audit.Record(db, principal, id, "token.revoked", "api_token", token.Id, new { token.Name, token.Prefix });
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });

        group.MapGet("/webhook-secret", async (Guid id, HttpRequest http, ClaimsPrincipal principal, HauntOpsDbContext db, CancellationToken ct) =>
        {
            if (await RoleOf(db, id, principal.GetUserId(), ct) is not ProjectRole.Owner and var role)
                return role is null ? Results.NotFound() : Forbidden();
            var secret = await db.WebhookSecrets.FirstOrDefaultAsync(w => w.ProjectId == id, ct);
            return Results.Ok(ToDto(secret, id));
        });

        // Creates the signing secret, or replaces it (the old one stops working immediately).
        group.MapPost("/webhook-secret", async (Guid id, ClaimsPrincipal principal, HauntOpsDbContext db, SecretProtector protector, CancellationToken ct) =>
        {
            var userId = principal.GetUserId();
            if (await RoleOf(db, id, userId, ct) is not ProjectRole.Owner and var role)
                return role is null ? Results.NotFound() : Forbidden();
            if (!protector.IsConfigured) return Results.Problem(protector.Problem, statusCode: StatusCodes.Status409Conflict);
            var value = NewSecret("whsec_");
            var secret = await db.WebhookSecrets.FirstOrDefaultAsync(w => w.ProjectId == id, ct);
            if (secret is null)
            {
                secret = new WebhookSecret { ProjectId = id };
                db.WebhookSecrets.Add(secret);
            }
            secret.Ciphertext = protector.Protect(value, WebhookAssociatedData(id));
            secret.Hint = SecretProtector.Hint(value);
            secret.CreatedBy = userId;
            secret.CreatedAt = DateTimeOffset.UtcNow;
            secret.LastUsedAt = null;
            Audit.Record(db, principal, id, "webhook_secret.rotated", "webhook_secret", id, new { secret.Hint });
            await db.SaveChangesAsync(ct);
            return Results.Ok(new CreatedWebhookSecretDto(ToDto(secret, id), value));
        }).RequireRateLimiting("actions");

        group.MapDelete("/webhook-secret", async (Guid id, ClaimsPrincipal principal, HauntOpsDbContext db, CancellationToken ct) =>
        {
            if (await RoleOf(db, id, principal.GetUserId(), ct) is not ProjectRole.Owner and var role)
                return role is null ? Results.NotFound() : Forbidden();
            if (await db.WebhookSecrets.Where(w => w.ProjectId == id).ExecuteDeleteAsync(ct) > 0)
            {
                Audit.Record(db, principal, id, "webhook_secret.deleted", "webhook_secret", id);
                await db.SaveChangesAsync(ct);
            }
            return Results.NoContent();
        });
    }

    internal static IResult Forbidden() =>
        Results.Problem("Only project owners can manage ingestion credentials.", statusCode: StatusCodes.Status403Forbidden);

    internal static Task<ProjectRole?> RoleOf(HauntOpsDbContext db, Guid projectId, Guid userId, CancellationToken ct) =>
        db.ProjectMembers.Where(m => m.ProjectId == projectId && m.UserId == userId).Select(m => (ProjectRole?)m.Role).FirstOrDefaultAsync(ct);

    private static TokenDto ToDto(ApiToken t) => new(t.Id, t.Name, t.Prefix, t.CreatedAt, t.LastUsedAt, t.RevokedAt);

    private static WebhookSecretDto ToDto(WebhookSecret? s, Guid projectId) =>
        new(s is not null, s?.Hint, s?.CreatedAt, s?.LastUsedAt, $"/api/v1/webhooks/alerts/{projectId}");
}
