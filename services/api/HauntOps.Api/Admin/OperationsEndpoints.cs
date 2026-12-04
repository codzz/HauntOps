using System.Security.Claims;
using System.Text.Json;
using HauntOps.Api.Auth;
using HauntOps.Api.Investigations;
using HauntOps.Domain;
using HauntOps.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace HauntOps.Api.Admin;

public record AdminJobDto(
    Guid JobId, Guid InvestigationId, Guid IncidentId, string IncidentTitle, Guid ProjectId, string ProjectName,
    JobStatus Status, InvestigationStatus InvestigationStatus, int Attempts, int MaxAttempts, string? LastError,
    DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);

/// <summary>
/// Operator view of the investigation job queue. Administrators see jobs across all projects (the queue is an
/// installation-wide resource), but only operational metadata: titles, states and redacted errors, not evidence.
/// </summary>
public static class OperationsEndpoints
{
    public const string RetryRequestedEventType = "investigation.retry_requested";
    private static readonly JobStatus[] Retryable = [JobStatus.DeadLettered, JobStatus.Failed];

    public static void MapOperationsEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/v1/admin/jobs").RequireAdmin();

        group.MapGet("/", async (JobStatus? status, HauntOpsDbContext db, CancellationToken ct) =>
        {
            var wanted = status ?? JobStatus.DeadLettered;
            var counts = await db.InvestigationJobs.GroupBy(j => j.Status).Select(g => new { Status = g.Key, Count = g.Count() }).ToListAsync(ct);
            var rows = await db.InvestigationJobs
                .Where(j => j.Status == wanted)
                .OrderByDescending(j => j.UpdatedAt)
                .Take(100)
                .Join(db.Investigations, j => j.InvestigationId, v => v.Id, (j, v) => new { Job = j, Investigation = v })
                .Select(x => new
                {
                    x.Job, x.Investigation,
                    IncidentTitle = db.Incidents.Where(i => i.Id == x.Investigation.IncidentId).Select(i => i.Title).First(),
                    ProjectName = db.Projects.Where(p => p.Id == x.Job.ProjectId).Select(p => p.Name).First()
                })
                .ToListAsync(ct);
            return Results.Ok(new
            {
                counts = Enum.GetValues<JobStatus>().ToDictionary(s => s.ToString(), s => counts.FirstOrDefault(c => c.Status == s)?.Count ?? 0),
                items = rows.Select(r => new AdminJobDto(
                    r.Job.Id, r.Investigation.Id, r.Investigation.IncidentId, r.IncidentTitle, r.Job.ProjectId, r.ProjectName,
                    r.Job.Status, r.Investigation.Status, r.Job.Attempts, r.Job.MaxAttempts, r.Job.LastError, r.Job.CreatedAt, r.Job.UpdatedAt))
            });
        });

        group.MapPost("/{id:guid}/retry", async (Guid id, ClaimsPrincipal principal, HauntOpsDbContext db, CancellationToken ct) =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var job = await db.InvestigationJobs.FromSql($"SELECT * FROM investigation_jobs WHERE id = {id} FOR UPDATE").FirstOrDefaultAsync(ct);
            if (job is null) return Results.NotFound();
            if (!Retryable.Contains(job.Status))
                return Results.Problem($"Only dead-lettered or failed jobs can be retried. This job is {job.Status}.", statusCode: StatusCodes.Status409Conflict);

            var investigation = await db.Investigations.FirstAsync(v => v.Id == job.InvestigationId, ct);
            var incident = await db.Incidents.FirstAsync(i => i.Id == investigation.IncidentId, ct);
            var now = DateTimeOffset.UtcNow;

            // The job keeps its id and idempotency key, so stages that already finished are reused, not repeated.
            job.Status = JobStatus.Queued;
            job.Attempts = 0;
            job.AvailableAt = now;
            job.LockedBy = null;
            job.LeaseExpiresAt = null;
            job.UpdatedAt = now;
            investigation.Status = InvestigationStatus.Queued;
            investigation.CompletedAt = null;
            if (incident.Status != IncidentStatus.Resolved) incident.Status = IncidentStatus.Investigating;

            var evt = new IncidentEvent
            {
                Id = Guid.NewGuid(), ProjectId = job.ProjectId, IncidentId = incident.Id, InvestigationId = investigation.Id,
                Type = RetryRequestedEventType, Origin = DataOrigin.Live, CreatedAt = now,
                Payload = JsonSerializer.Serialize(new { jobId = job.Id, requestedBy = principal.GetUserId(), previousError = job.LastError })
            };
            db.IncidentEvents.Add(evt);
            db.OutboxMessages.Add(OutboxMessages.ForEvent(evt, now));

            try
            {
                await db.SaveChangesAsync(ct);
                await tx.CommitAsync(ct);
            }
            catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: "ux_investigations_one_active_per_incident" })
            {
                return Results.Problem("Another investigation is already queued or running for this incident. Wait for it to finish before retrying this one.",
                    statusCode: StatusCodes.Status409Conflict);
            }
            return Results.Ok(new { jobId = job.Id, investigationId = investigation.Id, status = job.Status });
        }).RequireRateLimiting("actions");
    }
}
