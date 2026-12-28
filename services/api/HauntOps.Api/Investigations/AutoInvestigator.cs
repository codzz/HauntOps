using System.Text.Json;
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
/// A project runs a limited number of automatic investigations at once. An incident that arrives while the limit is reached
/// is marked and waits for a person: it is not picked up later, so a burst of alerts cannot build a queue.
/// </summary>
public sealed class AutoInvestigator(IServiceScopeFactory scopes, IConfiguration configuration, ILogger<AutoInvestigator> logger) : BackgroundService
{
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(15);
    public const string SkippedEventType = "incident.auto_investigate_skipped";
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
                        && x.Incident.AutoInvestigateSkippedAtLimit == null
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
            db.ChangeTracker.Clear();
            try
            {
                if (await StartOrSkipAsync(db, item.IncidentId, item.RequestedBy, modelOrigin, ct)) started++;
            }
            catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
            {
                // Someone started one by hand at the same moment; theirs stands.
                db.ChangeTracker.Clear();
            }
        }
        return started;
    }

    /// <summary>Starts the incident's investigation, or marks the incident when the project's limit is reached. True when it started one.</summary>
    private static async Task<bool> StartOrSkipAsync(HauntOpsDbContext db, Guid incidentId, Guid requestedBy, DataOrigin modelOrigin, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        // Locking the project makes counting and starting one step, also with several API instances. NO KEY UPDATE lets
        // new incidents and logs, which refer to the project, be stored meanwhile.
        var project = await db.Projects.FromSql(
            $"SELECT p.* FROM projects p JOIN incidents i ON i.project_id = p.id WHERE i.id = {incidentId} FOR NO KEY UPDATE OF p").FirstOrDefaultAsync(ct);
        var incident = await db.Incidents.FirstOrDefaultAsync(i => i.Id == incidentId, ct);
        // Another instance, a person or an owner may have acted since the list was read.
        if (project is not { AutoInvestigate: true } || incident is not { AutoInvestigateSkippedAtLimit: null }
            || incident.Status == IncidentStatus.Resolved || await db.Investigations.AnyAsync(v => v.IncidentId == incidentId, ct)) return false;

        var active = await db.Investigations.CountAsync(v => v.ProjectId == project.Id && v.Automatic
            && (v.Status == InvestigationStatus.Queued || v.Status == InvestigationStatus.Running), ct);
        var now = DateTimeOffset.UtcNow;
        var start = active < project.AutoInvestigateLimit;
        if (start)
        {
            var (investigation, _) = InvestigationEndpoints.Enqueue(db, incident, requestedBy, modelOrigin, now, automatic: true);
            Audit.Record(db, null, project.Id, "investigation.started", "investigation", investigation.Id,
                new { incidentId, modelOrigin = modelOrigin.ToString(), automatic = true, requestedBy });
        }
        else
        {
            incident.AutoInvestigateSkippedAtLimit = project.AutoInvestigateLimit;
            var skipped = new IncidentEvent
            {
                Id = Guid.NewGuid(), ProjectId = project.Id, IncidentId = incidentId, Type = SkippedEventType,
                Payload = JsonSerializer.Serialize(new { limit = project.AutoInvestigateLimit, active }),
                Origin = DataOrigin.Live, CreatedAt = now
            };
            db.IncidentEvents.Add(skipped);
            db.OutboxMessages.Add(OutboxMessages.ForEvent(skipped, now));
            Audit.Record(db, null, project.Id, "investigation.auto_skipped", "incident", incidentId, new { limit = project.AutoInvestigateLimit, active });
        }
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return start;
    }
}
