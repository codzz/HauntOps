using System.Security.Claims;
using System.Text.Json;
using HauntOps.Api.Approvals;
using HauntOps.Api.Auth;
using HauntOps.Api.Investigations;
using HauntOps.Api.Lists;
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
    private const int MaxPageSize = 100;

    /// <summary>The <c>status</c> value that turns the status filter off.</summary>
    private const string AllStatuses = "All";

    /// <summary>
    /// Sort allow-list for the jobs list. Every order ends with updated time descending, then id, so paging is a
    /// partition when values tie. Status is stored as text, so it is ordered by enum rank (a SQL <c>CASE</c>).
    /// </summary>
    private static readonly IReadOnlyList<SortOption<InvestigationJob>> JobSorts =
    [
        new("updatedAt", true, (q, desc) => q.OrderByDirection(j => j.UpdatedAt, desc).ThenBy(j => j.Id)),
        new("createdAt", true, (q, desc) => Tiebreak(q.OrderByDirection(j => j.CreatedAt, desc))),
        new("status", false, (q, desc) => Tiebreak(q.OrderByDirection(j =>
            j.Status == JobStatus.Queued ? 0
            : j.Status == JobStatus.Running ? 1
            : j.Status == JobStatus.Succeeded ? 2
            : j.Status == JobStatus.Failed ? 3
            : 4, desc))),
        new("attempts", true, (q, desc) => Tiebreak(q.OrderByDirection(j => j.Attempts, desc)))
    ];

    private static IOrderedQueryable<InvestigationJob> Tiebreak(IOrderedQueryable<InvestigationJob> query) =>
        query.ThenByDescending(j => j.UpdatedAt).ThenBy(j => j.Id);

    /// <summary>
    /// Absent gives <see cref="JobStatus.DeadLettered"/>, <c>All</c> gives no filter (null), otherwise a case-insensitive
    /// enum name. Not <c>Enum.TryParse</c>, which also accepts numbers such as "3".
    /// </summary>
    private static bool TryParseStatus(string? value, out JobStatus? status)
    {
        status = JobStatus.DeadLettered;
        if (string.IsNullOrEmpty(value)) return true;
        if (string.Equals(value, AllStatuses, StringComparison.OrdinalIgnoreCase))
        {
            status = null;
            return true;
        }
        var name = Enum.GetNames<JobStatus>().FirstOrDefault(n => string.Equals(n, value, StringComparison.OrdinalIgnoreCase));
        if (name is null) return false;
        status = Enum.Parse<JobStatus>(name);
        return true;
    }

    public static void MapOperationsEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/v1/admin/jobs").RequireAdmin();

        // Status is bound as a string and checked here, after the admin filter, so a non-admin gets 403 for any value
        // (an enum parameter fails binding before endpoint filters run).
        group.MapGet("/", async (string? status, int? skip, int? take, string? sort, string? dir, HauntOpsDbContext db, CancellationToken ct) =>
        {
            var statusOk = TryParseStatus(status, out var wanted);
            var listOk = ListQuery.TryParse(skip, take, sort, dir, defaultTake: MaxPageSize, maxTake: MaxPageSize, JobSorts, JobSorts[0],
                out var list, out var problem);
            if (!statusOk || !listOk)
            {
                var errors = new Dictionary<string, string[]>();
                if (!statusOk) errors["status"] = [$"Status must be {AllStatuses} or one of: {string.Join(", ", Enum.GetNames<JobStatus>())}."];
                if (!listOk && problem is IValueHttpResult { Value: HttpValidationProblemDetails details })
                    foreach (var (key, messages) in details.Errors) errors[key] = messages;
                return Results.ValidationProblem(errors);
            }

            var counts = await db.InvestigationJobs.GroupBy(j => j.Status).Select(g => new { Status = g.Key, Count = g.Count() }).ToListAsync(ct);
            var filtered = wanted is { } s ? db.InvestigationJobs.Where(j => j.Status == s) : db.InvestigationJobs;
            var total = await filtered.CountAsync(ct);
            var rows = await list.Sort.Order(filtered, list.Descending)
                .Skip(list.Skip)
                .Take(list.Take ?? MaxPageSize)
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
                total,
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
            var previous = job.Status;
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
            Audit.Record(db, principal, job.ProjectId, "job.retried", "investigation", job.InvestigationId, new { jobId = job.Id, previousStatus = previous.ToString() });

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
