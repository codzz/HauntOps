using System.Security.Claims;
using System.Text.Json;
using HauntOps.Api.Auth;
using HauntOps.Domain;
using HauntOps.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace HauntOps.Api.Approvals;

public record AuditEventDto(long Id, Guid? ActorId, string? ActorEmail, string Action, string TargetType, string? TargetId,
    JsonElement Details, DateTimeOffset CreatedAt);

/// <summary>Writes audit entries in the caller's unit of work, so an action and its audit entry commit together.</summary>
public static class Audit
{
    public static void Record(HauntOpsDbContext db, ClaimsPrincipal? actor, Guid? projectId, string action, string targetType,
        object? targetId, object? details = null)
    {
        db.AuditEvents.Add(new AuditEvent
        {
            ProjectId = projectId,
            ActorId = actor?.Identity?.IsAuthenticated == true ? actor.GetUserId() : null,
            ActorEmail = actor?.FindFirst(ClaimTypes.Email)?.Value,
            Action = action,
            TargetType = targetType,
            TargetId = targetId?.ToString(),
            Details = JsonSerializer.Serialize(details ?? new { }),
            CreatedAt = DateTimeOffset.UtcNow
        });
    }

    public static void MapAuditEndpoints(this WebApplication app)
    {
        // Owners read their project's audit trail; newest first, paged by id.
        app.MapGet("/api/v1/projects/{id:guid}/audit", async (Guid id, long? beforeId, ClaimsPrincipal principal, HauntOpsDbContext db, CancellationToken ct) =>
        {
            var userId = principal.GetUserId();
            var role = await db.ProjectMembers.Where(m => m.ProjectId == id && m.UserId == userId).Select(m => (ProjectRole?)m.Role).FirstOrDefaultAsync(ct);
            if (role is null) return Results.NotFound();
            if (role != ProjectRole.Owner) return Results.Problem("Only project owners can read the audit trail.", statusCode: StatusCodes.Status403Forbidden);
            var query = db.AuditEvents.Where(a => a.ProjectId == id);
            if (beforeId is not null) query = query.Where(a => a.Id < beforeId);
            var rows = await query.OrderByDescending(a => a.Id).Take(100).ToListAsync(ct);
            return Results.Ok(rows.Select(a => new AuditEventDto(a.Id, a.ActorId, a.ActorEmail, a.Action, a.TargetType, a.TargetId,
                JsonDocument.Parse(a.Details).RootElement.Clone(), a.CreatedAt)));
        }).RequireAuthorization();

        // Administrators read installation events: sign-ins, users, model settings, first-run setup, and everything that
        // belonged to a project that has since been deleted (including the deletion itself). Newest first, paged by id.
        app.MapGet("/api/v1/admin/audit", async (long? beforeId, HauntOpsDbContext db, CancellationToken ct) =>
        {
            var query = db.AuditEvents.Where(a => a.ProjectId == null || !db.Projects.Any(p => p.Id == a.ProjectId));
            if (beforeId is not null) query = query.Where(a => a.Id < beforeId);
            var rows = await query.OrderByDescending(a => a.Id).Take(100).ToListAsync(ct);
            return Results.Ok(rows.Select(a => new AuditEventDto(a.Id, a.ActorId, a.ActorEmail, a.Action, a.TargetType, a.TargetId,
                JsonDocument.Parse(a.Details).RootElement.Clone(), a.CreatedAt)));
        }).RequireAdmin();
    }
}
