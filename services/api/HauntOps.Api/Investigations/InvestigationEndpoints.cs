using System.Security.Claims;
using System.Text.Json;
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
        var modelOrigin = (app.Configuration["HAUNTOPS_MODEL_MODE"] ?? "replay").Trim().ToLowerInvariant() == "live"
            ? DataOrigin.Live
            : DataOrigin.Recorded;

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
            var investigation = new Investigation
            {
                Id = Guid.NewGuid(), ProjectId = incident.ProjectId, IncidentId = incident.Id,
                Status = InvestigationStatus.Queued, ModelOrigin = modelOrigin, CreatedAt = now
            };
            var payload = new InvestigationJobPayload
            {
                SchemaVersion = 1, InvestigationId = investigation.Id, IncidentId = incident.Id,
                ProjectId = incident.ProjectId, RequestedBy = userId, RequestedAt = now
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
