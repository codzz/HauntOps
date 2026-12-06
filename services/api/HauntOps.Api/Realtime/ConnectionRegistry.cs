using System.Collections.Concurrent;
using Microsoft.AspNetCore.SignalR;

namespace HauntOps.Api.Realtime;

/// <summary>
/// Open live-update connections and the investigations each one joined. The cookie is only checked when a connection
/// starts, so when access ends (a member is removed, a password is changed or reset, an account is disabled, or the user
/// signs out everywhere) the API uses this registry to take the connection out of the groups or close it.
/// One API instance; a restart drops every connection anyway.
/// </summary>
public sealed class ConnectionRegistry(IHubContext<InvestigationHub> hub)
{
    private sealed record Entry(Guid UserId, HubCallerContext Context, ConcurrentDictionary<Guid, Guid> Investigations);

    // connection id -> entry; Investigations maps investigation id -> project id.
    private readonly ConcurrentDictionary<string, Entry> _connections = new();

    public void Connected(HubCallerContext context, Guid userId) =>
        _connections[context.ConnectionId] = new Entry(userId, context, new ConcurrentDictionary<Guid, Guid>());

    public void Disconnected(string connectionId) => _connections.TryRemove(connectionId, out _);

    public void Joined(string connectionId, Guid investigationId, Guid projectId)
    {
        if (_connections.TryGetValue(connectionId, out var entry)) entry.Investigations[investigationId] = projectId;
    }

    public void Left(string connectionId, Guid investigationId)
    {
        if (_connections.TryGetValue(connectionId, out var entry)) entry.Investigations.TryRemove(investigationId, out _);
    }

    /// <summary>The user lost access to one project: their open connections stop receiving its investigations.</summary>
    public async Task RevokeProjectAsync(Guid userId, Guid projectId)
    {
        foreach (var (connectionId, entry) in _connections.Where(c => c.Value.UserId == userId))
        {
            foreach (var (investigationId, _) in entry.Investigations.Where(i => i.Value == projectId))
            {
                await hub.Groups.RemoveFromGroupAsync(connectionId, InvestigationHub.GroupName(investigationId));
                entry.Investigations.TryRemove(investigationId, out _);
            }
        }
    }

    /// <summary>The user's sessions ended: close their connections. A browser that is still signed in reconnects.</summary>
    public void CloseUser(Guid userId)
    {
        foreach (var entry in _connections.Values.Where(e => e.UserId == userId)) entry.Context.Abort();
    }

    public int CountFor(Guid userId) => _connections.Values.Count(e => e.UserId == userId);
}
