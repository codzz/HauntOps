using System.Security.Claims;
using HauntOps.Api.Approvals;
using HauntOps.Api.Auth;
using HauntOps.Domain;
using HauntOps.Infrastructure.Persistence;
using HauntOps.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;

namespace HauntOps.Api.Ingestion;

public record AlertTokenDto(
    bool Configured, string? Hint, DateTimeOffset? CreatedAt, DateTimeOffset? LastUsedAt, string AlertmanagerUrl, string GrafanaUrl);
public record CreatedAlertTokenDto(AlertTokenDto Token, string Value);

/// <summary>
/// The bearer token of the Alertmanager and Grafana receivers (docs/specs/alert-receivers). One per project, shown
/// once, stored as a hash. It only delivers alerts. Owners only.
/// </summary>
public static class AlertTokenEndpoints
{
    /// <summary>Differs from the log token prefix, so neither token is ever accepted for the other purpose.</summary>
    public const string Prefix = "hopa_";

    public static void MapAlertTokenEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/v1/projects/{id:guid}/alert-token").RequireAuthorization();

        group.MapGet("", async (Guid id, ClaimsPrincipal principal, HauntOpsDbContext db, CancellationToken ct) =>
        {
            if (await IngestionCredentials.RoleOf(db, id, principal.GetUserId(), ct) is not ProjectRole.Owner and var role)
                return role is null ? Results.NotFound() : IngestionCredentials.Forbidden();
            return Results.Ok(ToDto(await db.AlertTokens.FirstOrDefaultAsync(t => t.ProjectId == id, ct), id));
        });

        // Creates the token, or replaces it (the old one stops working immediately).
        group.MapPost("", async (Guid id, ClaimsPrincipal principal, HauntOpsDbContext db, CancellationToken ct) =>
        {
            var userId = principal.GetUserId();
            if (await IngestionCredentials.RoleOf(db, id, userId, ct) is not ProjectRole.Owner and var role)
                return role is null ? Results.NotFound() : IngestionCredentials.Forbidden();
            var value = IngestionCredentials.NewSecret(Prefix);
            var token = await db.AlertTokens.FirstOrDefaultAsync(t => t.ProjectId == id, ct);
            if (token is null)
            {
                token = new AlertToken { ProjectId = id };
                db.AlertTokens.Add(token);
            }
            token.TokenHash = IngestionCredentials.Hash(value);
            token.Hint = SecretProtector.Hint(value);
            token.CreatedBy = userId;
            token.CreatedAt = DateTimeOffset.UtcNow;
            token.LastUsedAt = null;
            Audit.Record(db, principal, id, "alert_token.created", "alert_token", id, new { token.Hint });
            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException { SqlState: Npgsql.PostgresErrorCodes.UniqueViolation })
            {
                return Results.Problem("An alert token was created at the same time from somewhere else. Reload to see it, or create a new one.",
                    statusCode: StatusCodes.Status409Conflict);
            }
            return Results.Ok(new CreatedAlertTokenDto(ToDto(token, id), value));
        }).RequireRateLimiting("actions");

        group.MapDelete("", async (Guid id, ClaimsPrincipal principal, HauntOpsDbContext db, CancellationToken ct) =>
        {
            if (await IngestionCredentials.RoleOf(db, id, principal.GetUserId(), ct) is not ProjectRole.Owner and var role)
                return role is null ? Results.NotFound() : IngestionCredentials.Forbidden();
            if (await db.AlertTokens.Where(t => t.ProjectId == id).ExecuteDeleteAsync(ct) > 0)
            {
                Audit.Record(db, principal, id, "alert_token.deleted", "alert_token", id);
                await db.SaveChangesAsync(ct);
            }
            return Results.NoContent();
        });
    }

    private static AlertTokenDto ToDto(AlertToken? t, Guid projectId)
    {
        var url = $"/api/v1/webhooks/alerts/{projectId}";
        return new(t is not null, t?.Hint, t?.CreatedAt, t?.LastUsedAt, url + "/alertmanager", url + "/grafana");
    }
}
