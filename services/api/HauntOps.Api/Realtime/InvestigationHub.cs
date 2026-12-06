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
public class InvestigationHub(HauntOpsDbContext db, ConnectionRegistry registry) : Hub
{
    public const string Path = "/api/hubs/investigations";
    public const string EventMethod = "investigationEvent";

    public static string GroupName(Guid investigationId) => $"investigation:{investigationId}";

    public override Task OnConnectedAsync()
    {
        registry.Connected(Context, Context.User!.GetUserId());
        return base.OnConnectedAsync();
    }

    public override Task OnDisconnectedAsync(Exception? exception)
    {
        registry.Disconnected(Context.ConnectionId);
        return base.OnDisconnectedAsync(exception);
    }

    public async Task JoinInvestigation(Guid investigationId)
    {
        var userId = Context.User!.GetUserId();
        var projectId = await db.Investigations
            .Where(v => v.Id == investigationId && db.AccessibleProjects(userId).Any(p => p.Id == v.ProjectId))
            .Select(v => (Guid?)v.ProjectId).FirstOrDefaultAsync();
        // Same answer for "does not exist" and "not yours", so other projects' ids are not revealed.
        if (projectId is null) throw new HubException("Investigation not found.");
        await Groups.AddToGroupAsync(Context.ConnectionId, GroupName(investigationId));
        registry.Joined(Context.ConnectionId, investigationId, projectId.Value);
    }

    public async Task LeaveInvestigation(Guid investigationId)
    {
        await Groups.RemoveFromGroupAsync(Context.ConnectionId, GroupName(investigationId));
        registry.Left(Context.ConnectionId, investigationId);
    }
}
