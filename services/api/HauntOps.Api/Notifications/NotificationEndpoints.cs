using System.Security.Claims;
using HauntOps.Api.Approvals;
using HauntOps.Api.Auth;
using HauntOps.Api.Email;
using HauntOps.Domain;
using HauntOps.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace HauntOps.Api.Notifications;

public record NotificationDto(Guid Id, string Kind, string Title, string Body, string Link, Guid? ProjectId, Guid? IncidentId,
    DateTimeOffset CreatedAt, DateTimeOffset? ReadAt);
public record NotificationListDto(int Unread, IReadOnlyList<NotificationDto> Items);
public record MarkReadRequest(List<Guid>? Ids, bool All);
public record AccountNotificationSettings(bool Email, bool EmailAvailable);
public record SaveAccountNotificationSettings(bool Email);
public record ProjectNotificationSettingsDto(bool Slack, bool SlackAvailable);
public record SaveProjectNotificationSettings(bool Slack);

/// <summary>Each user's notifications and email switch, and each project's Slack switch (owners).</summary>
public static class NotificationEndpoints
{
    private const int PageSize = 50;

    public static void MapNotificationEndpoints(this WebApplication app)
    {
        app.MapGet("/api/v1/notifications", async (bool? unread, ClaimsPrincipal principal, HauntOpsDbContext db, CancellationToken ct) =>
        {
            var userId = principal.GetUserId();
            var mine = db.Notifications.AsNoTracking().Where(n => n.UserId == userId);
            var count = await mine.CountAsync(n => n.ReadAt == null, ct);
            var items = await (unread == true ? mine.Where(n => n.ReadAt == null) : mine).OrderByDescending(n => n.CreatedAt).ThenByDescending(n => n.Id)
                .Take(PageSize)
                .Select(n => new NotificationDto(n.Id, n.Kind, n.Title, n.Body, n.Link, n.ProjectId, n.IncidentId, n.CreatedAt, n.ReadAt))
                .ToListAsync(ct);
            return Results.Ok(new NotificationListDto(count, items));
        }).RequireAuthorization();

        app.MapPost("/api/v1/notifications/read", async (MarkReadRequest request, ClaimsPrincipal principal, HauntOpsDbContext db, CancellationToken ct) =>
        {
            var userId = principal.GetUserId();
            var now = DateTimeOffset.UtcNow;
            var query = db.Notifications.Where(n => n.UserId == userId && n.ReadAt == null);
            if (!request.All)
            {
                var ids = request.Ids ?? [];
                if (ids.Count is 0 or > 200)
                    return Results.ValidationProblem(new Dictionary<string, string[]> { ["ids"] = ["Give 1 to 200 notification ids, or all."] });
                query = query.Where(n => ids.Contains(n.Id));
            }
            var marked = await query.ExecuteUpdateAsync(s => s.SetProperty(n => n.ReadAt, now), ct);
            return Results.Ok(new { marked });
        }).RequireAuthorization();

        app.MapGet("/api/v1/account/notifications", async (ClaimsPrincipal principal, HauntOpsDbContext db, EmailSettings email, CancellationToken ct) =>
        {
            var userId = principal.GetUserId();
            var on = await db.Users.Where(u => u.Id == userId).Select(u => u.EmailNotifications).FirstAsync(ct);
            return Results.Ok(new AccountNotificationSettings(on, email.IsConfigured));
        }).RequireAuthorization();

        app.MapPut("/api/v1/account/notifications", async (SaveAccountNotificationSettings request, ClaimsPrincipal principal, HauntOpsDbContext db,
            EmailSettings email, CancellationToken ct) =>
        {
            var user = await db.Users.FirstAsync(u => u.Id == principal.GetUserId(), ct);
            if (request.Email && !email.IsConfigured)
                return Results.Problem("Email is not set up on this installation (HAUNTOPS_SMTP_*).", statusCode: StatusCodes.Status409Conflict);
            if (user.EmailNotifications != request.Email)
            {
                user.EmailNotifications = request.Email;
                Audit.Record(db, principal, null, "user.notifications_changed", "user", user.Id, new { email = request.Email });
                await db.SaveChangesAsync(ct);
            }
            return Results.Ok(new AccountNotificationSettings(user.EmailNotifications, email.IsConfigured));
        }).RequireAuthorization().RequireRateLimiting("actions");

        app.MapGet("/api/v1/projects/{id:guid}/notifications", async (Guid id, ClaimsPrincipal principal, HauntOpsDbContext db, CancellationToken ct) =>
        {
            var userId = principal.GetUserId();
            if (!await db.ProjectMembers.AnyAsync(m => m.ProjectId == id && m.UserId == userId, ct)) return Results.NotFound();
            return Results.Ok(await ProjectSettingsAsync(db, id, ct));
        }).RequireAuthorization();

        app.MapPut("/api/v1/projects/{id:guid}/notifications", async (Guid id, SaveProjectNotificationSettings request, ClaimsPrincipal principal,
            HauntOpsDbContext db, CancellationToken ct) =>
        {
            var userId = principal.GetUserId();
            var role = await db.ProjectMembers.Where(m => m.ProjectId == id && m.UserId == userId).Select(m => (ProjectRole?)m.Role).FirstOrDefaultAsync(ct);
            if (role is null) return Results.NotFound();
            if (role != ProjectRole.Owner) return Results.Problem("Only project owners change notifications.", statusCode: StatusCodes.Status403Forbidden);
            if (request.Slack && !await db.Integrations.AnyAsync(i => i.ProjectId == id && i.Kind == IntegrationKind.Slack, ct))
                return Results.Problem("Connect Slack for this project first (Integrations).", statusCode: StatusCodes.Status409Conflict);
            var settings = await db.ProjectNotificationSettings.FirstOrDefaultAsync(s => s.ProjectId == id, ct);
            if (settings is null)
            {
                settings = new ProjectNotificationSettings { ProjectId = id };
                db.ProjectNotificationSettings.Add(settings);
            }
            if (settings.SlackEnabled != request.Slack || db.Entry(settings).State == EntityState.Added)
            {
                settings.SlackEnabled = request.Slack;
                settings.UpdatedBy = userId;
                settings.UpdatedAt = DateTimeOffset.UtcNow;
                Audit.Record(db, principal, id, "project.notifications_changed", "project", id, new { slack = request.Slack });
                await db.SaveChangesAsync(ct);
            }
            return Results.Ok(await ProjectSettingsAsync(db, id, ct));
        }).RequireAuthorization().RequireRateLimiting("actions");
    }

    private static async Task<ProjectNotificationSettingsDto> ProjectSettingsAsync(HauntOpsDbContext db, Guid id, CancellationToken ct) =>
        new(await db.ProjectNotificationSettings.AnyAsync(s => s.ProjectId == id && s.SlackEnabled, ct),
            await db.Integrations.AnyAsync(i => i.ProjectId == id && i.Kind == IntegrationKind.Slack, ct));
}
