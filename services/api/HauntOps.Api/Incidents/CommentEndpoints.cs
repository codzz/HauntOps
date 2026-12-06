using System.Security.Claims;
using HauntOps.Api.Approvals;
using HauntOps.Api.Auth;
using HauntOps.Domain;
using HauntOps.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace HauntOps.Api.Incidents;

public record CommentRequest(string? Body);

public record CommentDto(Guid Id, Guid? AuthorId, string? AuthorName, string Body, DateTimeOffset CreatedAt, bool CanDelete);

/// <summary>
/// Notes on an incident from project members. Plain text, shown oldest first. Authors delete their own comments; project
/// owners can delete any. Comments are not sent to the model.
/// </summary>
public static class CommentEndpoints
{
    public const int MaxBody = 10_000;
    private const int MaxComments = 500;

    public static void MapCommentEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/v1/incidents/{id:guid}/comments").RequireAuthorization();

        group.MapGet("", async (Guid id, ClaimsPrincipal principal, HauntOpsDbContext db, CancellationToken ct) =>
        {
            var userId = principal.GetUserId();
            var incident = await db.Incidents.AsNoTracking().FirstOrDefaultAsync(i => i.Id == id && db.AccessibleProjects(userId).Any(p => p.Id == i.ProjectId), ct);
            if (incident is null) return Results.NotFound();
            var owner = await IsOwnerAsync(db, incident.ProjectId, userId, ct);
            var rows = await db.IncidentComments.AsNoTracking().Where(c => c.IncidentId == id).OrderBy(c => c.CreatedAt).Take(MaxComments)
                .Select(c => new { c.Id, c.AuthorId, c.Body, c.CreatedAt, Name = db.Users.Where(u => u.Id == c.AuthorId).Select(u => u.DisplayName).FirstOrDefault() })
                .ToListAsync(ct);
            return Results.Ok(rows.Select(c => new CommentDto(c.Id, c.AuthorId, c.Name, c.Body, c.CreatedAt, owner || c.AuthorId == userId)));
        });

        group.MapPost("", async (Guid id, CommentRequest request, ClaimsPrincipal principal, HauntOpsDbContext db, CancellationToken ct) =>
        {
            var userId = principal.GetUserId();
            var incident = await db.Incidents.AsNoTracking().FirstOrDefaultAsync(i => i.Id == id && db.AccessibleProjects(userId).Any(p => p.Id == i.ProjectId), ct);
            if (incident is null) return Results.NotFound();
            var body = request.Body?.Trim();
            if (string.IsNullOrEmpty(body)) return Results.ValidationProblem(new Dictionary<string, string[]> { ["body"] = ["Write something first."] });
            if (body.Length > MaxBody) return Results.ValidationProblem(new Dictionary<string, string[]> { ["body"] = [$"A comment can be at most {MaxBody} characters."] });
            var comment = new IncidentComment
            {
                Id = Guid.NewGuid(), ProjectId = incident.ProjectId, IncidentId = id, AuthorId = userId, Body = body, CreatedAt = DateTimeOffset.UtcNow
            };
            db.IncidentComments.Add(comment);
            Audit.Record(db, principal, incident.ProjectId, "comment.added", "incident", id, new { commentId = comment.Id, length = body.Length });
            await db.SaveChangesAsync(ct);
            var name = await db.Users.Where(u => u.Id == userId).Select(u => u.DisplayName).FirstOrDefaultAsync(ct);
            return Results.Created($"/api/v1/incidents/{id}/comments/{comment.Id}", new CommentDto(comment.Id, userId, name, body, comment.CreatedAt, true));
        }).RequireRateLimiting("actions");

        group.MapDelete("/{commentId:guid}", async (Guid id, Guid commentId, ClaimsPrincipal principal, HauntOpsDbContext db, CancellationToken ct) =>
        {
            var userId = principal.GetUserId();
            var comment = await db.IncidentComments.FirstOrDefaultAsync(c => c.Id == commentId && c.IncidentId == id
                && db.AccessibleProjects(userId).Any(p => p.Id == c.ProjectId), ct);
            if (comment is null) return Results.NotFound();
            if (comment.AuthorId != userId && !await IsOwnerAsync(db, comment.ProjectId, userId, ct))
                return Results.Problem("Only the author or a project owner can delete a comment.", statusCode: StatusCodes.Status403Forbidden);
            db.IncidentComments.Remove(comment);
            Audit.Record(db, principal, comment.ProjectId, "comment.deleted", "incident", id, new { commentId });
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        }).RequireRateLimiting("actions");
    }

    private static Task<bool> IsOwnerAsync(HauntOpsDbContext db, Guid projectId, Guid userId, CancellationToken ct) =>
        db.ProjectMembers.AnyAsync(m => m.ProjectId == projectId && m.UserId == userId && m.Role == ProjectRole.Owner, ct);
}
