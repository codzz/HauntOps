using HauntOps.Api.Approvals;
using HauntOps.Api.Models;
using HauntOps.Domain;
using HauntOps.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace HauntOps.Api.Investigations;

/// <summary>
/// Starts one investigation for each new incident in a project with auto-investigate on, whatever opened the incident
/// (a person, the signed webhook, Alertmanager or Grafana, or log detection). Only incidents created after the switch was
/// turned on, and never investigated, are picked up; the owner who turned it on is recorded as the requester.
/// </summary>
public sealed class AutoInvestigator(IServiceScopeFactory scopes, IConfiguration configuration, ILogger<AutoInvestigator> logger) : BackgroundService
{
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(15);
    private const int BatchSize = 20;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = scopes.CreateScope();
                var started = await RunOnceAsync(scope.ServiceProvider.GetRequiredService<HauntOpsDbContext>(), configuration, stoppingToken);
                if (started > 0) logger.LogInformation("Auto-investigate started {Count} investigation(s).", started);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Auto-investigate pass failed; trying again next time.");
            }
            await Task.Delay(Interval, stoppingToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    /// <summary>One pass. Returns how many investigations it queued.</summary>
    public static async Task<int> RunOnceAsync(HauntOpsDbContext db, IConfiguration configuration, CancellationToken ct)
    {
        var due = await db.Incidents
            .Join(db.Projects.Where(p => p.AutoInvestigate && p.AutoInvestigateBy != null), i => i.ProjectId, p => p.Id, (i, p) => new { Incident = i, Project = p })
            .Where(x => x.Incident.CreatedAt >= x.Project.AutoInvestigateSince && x.Incident.Status != IncidentStatus.Resolved
                        && !db.Investigations.Any(v => v.IncidentId == x.Incident.Id)
                        // The requester must still be an owner with an enabled account; if not, nothing starts until an owner
                        // turns it on again (or the account is enabled again).
                        && db.ProjectMembers.Any(m => m.ProjectId == x.Project.Id && m.UserId == x.Project.AutoInvestigateBy && m.Role == ProjectRole.Owner)
                        && db.Users.Any(u => u.Id == x.Project.AutoInvestigateBy && !u.IsDisabled))
            .OrderBy(x => x.Incident.CreatedAt).Take(BatchSize)
            .Select(x => new { IncidentId = x.Incident.Id, RequestedBy = x.Project.AutoInvestigateBy!.Value })
            .ToListAsync(ct);
        if (due.Count == 0) return 0;

        var modelOrigin = await ModelEndpoints.EffectiveModeAsync(db, configuration, ct) == "live" ? DataOrigin.Live : DataOrigin.Recorded;
        var started = 0;
        foreach (var item in due)
        {
            var incident = await db.Incidents.SingleAsync(i => i.Id == item.IncidentId, ct);
            var (investigation, _) = InvestigationEndpoints.Enqueue(db, incident, item.RequestedBy, modelOrigin, DateTimeOffset.UtcNow);
            Audit.Record(db, null, incident.ProjectId, "investigation.started", "investigation", investigation.Id,
                new { incidentId = incident.Id, modelOrigin = modelOrigin.ToString(), automatic = true, requestedBy = item.RequestedBy });
            try
            {
                await db.SaveChangesAsync(ct);
                started++;
            }
            catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
            {
                // Someone started one by hand at the same moment; theirs stands.
                db.ChangeTracker.Clear();
            }
        }
        return started;
    }
}
