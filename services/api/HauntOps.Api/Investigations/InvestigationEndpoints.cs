using System.Security.Claims;
using System.Text.Json;
using HauntOps.Api.Approvals;
using HauntOps.Api.Auth;
using HauntOps.Contracts.InvestigationJobPayloadSchema;
using HauntOps.Domain;
using HauntOps.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace HauntOps.Api.Investigations;

public record InvestigationDto(
    Guid Id, Guid ProjectId, Guid IncidentId, InvestigationStatus Status, DataOrigin ModelOrigin,
    DateTimeOffset CreatedAt, DateTimeOffset? CompletedAt,
    JobStatus? JobStatus, int JobAttempts, int JobMaxAttempts, string? JobLastError);

public static class InvestigationEndpoints
{
    public const string QueuedEventType = "investigation.queued";
    private const int MaxEventsPerPage = 500;

    public static void MapInvestigationEndpoints(this WebApplication app)
    {
        app.MapPost("/api/v1/incidents/{id:guid}/investigate", async (
            Guid id, ClaimsPrincipal principal, HauntOpsDbContext db, ILoggerFactory loggers, CancellationToken ct) =>
        {
            var userId = principal.GetUserId();
            var incident = await db.Incidents
                .FirstOrDefaultAsync(i => i.Id == id && db.AccessibleProjects(userId).Any(p => p.Id == i.ProjectId), ct);
            if (incident is null) return Results.NotFound();

            // Idempotent: a queued or running investigation is returned instead of starting another one.
            var active = await FindActiveAsync(db, incident.Id, ct);
            if (active is not null) return Results.Ok(active);

            var now = DateTimeOffset.UtcNow;
            // The mode at queue time. The worker corrects it when it starts, if the model it actually uses differs.
            var modelOrigin = await HauntOps.Api.Models.ModelEndpoints.EffectiveModeAsync(db, app.Configuration, ct) == "live"
                ? DataOrigin.Live
                : DataOrigin.Recorded;
            var (investigation, job) = Enqueue(db, incident, userId, modelOrigin, now);
            Audit.Record(db, principal, incident.ProjectId, "investigation.started", "investigation", investigation.Id,
                new { incidentId = incident.Id, modelOrigin = modelOrigin.ToString() });

            // One SaveChanges call is one database transaction: the investigation, job, event,
            // outbox row and incident status are committed together or not at all.
            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: "ux_investigations_one_active_per_incident" })
            {
                // A concurrent request won the race. Return the investigation it created.
                loggers.CreateLogger("Investigations").LogInformation("Concurrent investigate request for incident {IncidentId}; returning the active investigation.", incident.Id);
                db.ChangeTracker.Clear();
                var winner = await FindActiveAsync(db, incident.Id, ct);
                return winner is null ? Results.Conflict() : Results.Ok(winner);
            }

            return Results.Accepted($"/api/v1/investigations/{investigation.Id}", ToDto(investigation, job));
        }).RequireAuthorization().RequireRateLimiting("actions");

        app.MapGet("/api/v1/incidents/{id:guid}/investigations", async (
            Guid id, ClaimsPrincipal principal, HauntOpsDbContext db, CancellationToken ct) =>
        {
            var userId = principal.GetUserId();
            var visible = await db.Incidents.AnyAsync(i => i.Id == id && db.AccessibleProjects(userId).Any(p => p.Id == i.ProjectId), ct);
            if (!visible) return Results.NotFound();
            // Order before projecting: EF cannot translate ordering on the projected record.
            var rows = await WithJobs(db, db.Investigations.Where(v => v.IncidentId == id).OrderByDescending(v => v.CreatedAt))
                .ToListAsync(ct);
            return Results.Ok(rows.Select(r => ToDto(r.Investigation, r.Job)));
        }).RequireAuthorization();

        app.MapGet("/api/v1/investigations/{id:guid}", async (
            Guid id, ClaimsPrincipal principal, HauntOpsDbContext db, CancellationToken ct) =>
        {
            var userId = principal.GetUserId();
            var row = await WithJobs(db, db.Investigations.Where(v => v.Id == id && db.AccessibleProjects(userId).Any(p => p.Id == v.ProjectId)))
                .FirstOrDefaultAsync(ct);
            return row is null ? Results.NotFound() : Results.Ok(ToDto(row.Investigation, row.Job));
        }).RequireAuthorization();

        // Any project member can stop a queued or running investigation, for example one that spends tokens on a model
        // after the cause is known. The job is marked failed and loses its lease, so the worker stops at its next step:
        // every stage checks the lease in the same transaction as its writes, so nothing is half written.
        app.MapPost("/api/v1/investigations/{id:guid}/cancel", async (
            Guid id, ClaimsPrincipal principal, HauntOpsDbContext db, CancellationToken ct) =>
        {
            var userId = principal.GetUserId();
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var investigation = await db.Investigations
                .FromSql($"SELECT * FROM investigations WHERE id = {id} FOR UPDATE")
                .FirstOrDefaultAsync(ct);
            if (investigation is null || !await db.AccessibleProjects(userId).AnyAsync(p => p.Id == investigation.ProjectId, ct)) return Results.NotFound();
            if (investigation.Status is not (InvestigationStatus.Queued or InvestigationStatus.Running))
                return Results.Problem($"This investigation is already {investigation.Status.ToString().ToLowerInvariant()}.", statusCode: StatusCodes.Status409Conflict);

            var now = DateTimeOffset.UtcNow;
            var email = principal.FindFirst(ClaimTypes.Email)?.Value ?? "a project member";
            await db.InvestigationJobs.Where(j => j.InvestigationId == id && (j.Status == JobStatus.Queued || j.Status == JobStatus.Running))
                .ExecuteUpdateAsync(u => u
                    .SetProperty(j => j.Status, JobStatus.Failed)
                    .SetProperty(j => j.LockedBy, (string?)null)
                    .SetProperty(j => j.LeaseExpiresAt, (DateTimeOffset?)null)
                    .SetProperty(j => j.LastError, $"Cancelled by {email}.")
                    .SetProperty(j => j.UpdatedAt, now), ct);
            investigation.Status = InvestigationStatus.Failed;
            investigation.CompletedAt = now;
            await db.Incidents.Where(i => i.Id == investigation.IncidentId && i.Status == IncidentStatus.Investigating)
                .ExecuteUpdateAsync(u => u.SetProperty(i => i.Status, IncidentStatus.Open), ct);
            var evt = new IncidentEvent
            {
                Id = Guid.NewGuid(), ProjectId = investigation.ProjectId, IncidentId = investigation.IncidentId, InvestigationId = id,
                Type = "investigation.cancelled", Payload = JsonSerializer.Serialize(new { cancelledBy = userId }),
                Origin = DataOrigin.Live, CreatedAt = now
            };
            db.IncidentEvents.Add(evt);
            db.OutboxMessages.Add(OutboxMessages.ForEvent(evt, now));
            Audit.Record(db, principal, investigation.ProjectId, "investigation.cancelled", "investigation", id);
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            var row = await WithJobs(db, db.Investigations.Where(v => v.Id == id)).FirstAsync(ct);
            return Results.Ok(ToDto(row.Investigation, row.Job));
        }).RequireAuthorization().RequireRateLimiting("actions");

        // Reconnect recovery: clients pass the last sequence they saw and receive everything after it, in order.
        app.MapGet("/api/v1/investigations/{id:guid}/events", async (
            Guid id, long? afterSequence, ClaimsPrincipal principal, HauntOpsDbContext db, CancellationToken ct) =>
        {
            var userId = principal.GetUserId();
            var visible = await db.Investigations.AnyAsync(v => v.Id == id && db.AccessibleProjects(userId).Any(p => p.Id == v.ProjectId), ct);
            if (!visible) return Results.NotFound();
            var after = afterSequence ?? 0;
            var events = await db.IncidentEvents
                .Where(e => e.InvestigationId == id && e.Sequence > after)
                .OrderBy(e => e.Sequence)
                .Take(MaxEventsPerPage)
                .ToListAsync(ct);
            return Results.Ok(events.Select(EventMessages.ToMessage));
        }).RequireAuthorization();
    }

    /// <summary>
    /// Adds an investigation, its job, the queued event and its outbox row to the unit of work, and marks the incident as
    /// being investigated. The caller saves (one transaction). Used by the investigate endpoint and by auto-investigate.
    /// </summary>
    public static (Investigation Investigation, InvestigationJob Job) Enqueue(HauntOpsDbContext db, Incident incident, Guid requestedBy,
        DataOrigin modelOrigin, DateTimeOffset now, bool automatic = false)
    {
        var investigation = new Investigation
        {
            Id = Guid.NewGuid(), ProjectId = incident.ProjectId, IncidentId = incident.Id,
            Status = InvestigationStatus.Queued, ModelOrigin = modelOrigin, Automatic = automatic, CreatedAt = now
        };
        var payload = new InvestigationJobPayload
        {
            SchemaVersion = 1, InvestigationId = investigation.Id, IncidentId = incident.Id,
            ProjectId = incident.ProjectId, RequestedBy = requestedBy, RequestedAt = now
        };
        var job = new InvestigationJob
        {
            Id = Guid.NewGuid(), ProjectId = incident.ProjectId, InvestigationId = investigation.Id,
            Status = JobStatus.Queued, AvailableAt = now, CreatedAt = now, UpdatedAt = now,
            IdempotencyKey = $"investigation:{investigation.Id}",
            Payload = JsonSerializer.Serialize(payload)
        };
        var queued = new IncidentEvent
        {
            Id = Guid.NewGuid(), ProjectId = incident.ProjectId, IncidentId = incident.Id,
            InvestigationId = investigation.Id, Type = QueuedEventType, Origin = DataOrigin.Live, CreatedAt = now,
            Payload = JsonSerializer.Serialize(new { investigationId = investigation.Id, jobId = job.Id })
        };
        // A resolved incident stays resolved when it is investigated again; reopening is an explicit action.
        if (incident.Status != IncidentStatus.Resolved) incident.Status = IncidentStatus.Investigating;
        db.Investigations.Add(investigation);
        db.InvestigationJobs.Add(job);
        db.IncidentEvents.Add(queued);
        db.OutboxMessages.Add(OutboxMessages.ForEvent(queued, now));
        return (investigation, job);
    }

    private sealed record InvestigationWithJob(Investigation Investigation, InvestigationJob? Job);

    private static IQueryable<InvestigationWithJob> WithJobs(HauntOpsDbContext db, IQueryable<Investigation> investigations) =>
        investigations.Select(v => new InvestigationWithJob(
            v,
            db.InvestigationJobs.Where(j => j.InvestigationId == v.Id).OrderByDescending(j => j.CreatedAt).FirstOrDefault()));

    private static async Task<InvestigationDto?> FindActiveAsync(HauntOpsDbContext db, Guid incidentId, CancellationToken ct)
    {
        var row = await WithJobs(db, db.Investigations.Where(v =>
                v.IncidentId == incidentId && (v.Status == InvestigationStatus.Queued || v.Status == InvestigationStatus.Running)))
            .FirstOrDefaultAsync(ct);
        return row is null ? null : ToDto(row.Investigation, row.Job);
    }

    private static InvestigationDto ToDto(Investigation v, InvestigationJob? j) => new(
        v.Id, v.ProjectId, v.IncidentId, v.Status, v.ModelOrigin, v.CreatedAt, v.CompletedAt,
        j?.Status, j?.Attempts ?? 0, j?.MaxAttempts ?? 0, j?.LastError);
}
