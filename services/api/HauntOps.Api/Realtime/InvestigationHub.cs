using HauntOps.Api.Auth;
using HauntOps.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace HauntOps.Api.Realtime;

/// <summary>
/// Live investigation events. Clients join one group per investigation after a project access check.
/// SignalR is a notification channel only: PostgreSQL holds the durable history, and clients
/// recover missed events through GET /api/v1/investigations/{id}/events.
/// </summary>
[Authorize]
public class InvestigationHub(HauntOpsDbContext db) : Hub
{
    public const string Path = "/api/hubs/investigations";
    public const string EventMethod = "investigationEvent";

    public static string GroupName(Guid investigationId) => $"investigation:{investigationId}";

    public async Task JoinInvestigation(Guid investigationId)
    {
        var userId = Context.User!.GetUserId();
        var visible = await db.Investigations.AnyAsync(v =>
            v.Id == investigationId && db.AccessibleProjects(userId).Any(p => p.Id == v.ProjectId));
        // Same answer for "does not exist" and "not yours", so other projects' ids are not revealed.
        if (!visible) throw new HubException("Investigation not found.");
        await Groups.AddToGroupAsync(Context.ConnectionId, GroupName(investigationId));
    }

    public Task LeaveInvestigation(Guid investigationId) =>
        Groups.RemoveFromGroupAsync(Context.ConnectionId, GroupName(investigationId));
}
