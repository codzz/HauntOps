using System.Security.Claims;
using System.Text.RegularExpressions;
using HauntOps.Api.Auth;
using HauntOps.Api.Lists;
using HauntOps.Domain;
using HauntOps.Infrastructure.Persistence;
using HauntOps.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;

namespace HauntOps.Api.Detection;

/// <summary>
/// Incident-scoped reads of what the log detector found: the incident's detection records and the stored log records
/// that formed each burst. Members of the incident's project only; anyone else gets 404, the same answer as for an
/// incident that does not exist.
/// </summary>
public static class DetectionReadEndpoints
{
    /// <summary>Upper bound on detection records returned for one incident. X-Total-Count gives the full size.</summary>
    public const int MaxDetectionRecords = 200;

    /// <summary>Default and maximum page of matching log records (R12.2: at most 50 per detection record).</summary>
    public const int MaxLogPageSize = 50;

    /// <summary>Shown instead of a message whose redaction did not finish in time, so unredacted text is never returned.</summary>
    public const string RedactionUnavailable = "[message withheld: redaction did not finish]";

    /// <summary>Matching log records are listed in time order; id breaks ties so paging is a partition.</summary>
    private static readonly IReadOnlyList<SortOption<LogRecord>> LogSorts =
    [
        new("loggedAt", false, (q, desc) => q.OrderByDirection(l => l.LoggedAt, desc).ThenByDirection(l => l.Id, desc))
    ];

    public static void MapDetectionReadEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/v1/incidents/{id:guid}/detections").RequireAuthorization();

        group.MapGet("", async (Guid id, ClaimsPrincipal principal, HttpResponse response, HauntOpsDbContext db, CancellationToken ct) =>
        {
            var userId = principal.GetUserId();
            if (!await IncidentVisible(db, id, userId, ct)) return Results.NotFound();

            var query = RecordsOf(db, id, userId);
            var rows = await query
                .OrderByDescending(r => r.WindowStart).ThenByDescending(r => r.CreatedAt).ThenBy(r => r.Id)
                .Take(MaxDetectionRecords)
                .ToListAsync(ct);
            ListQuery.SetTotal(response, rows.Count < MaxDetectionRecords ? rows.Count : await query.CountAsync(ct));
            return Results.Ok(rows.Select(ToDto));
        });

        group.MapGet("/logs", async (Guid id, Guid? detectionRecordId, int? skip, int? take, string? sort, string? dir,
            ClaimsPrincipal principal, HttpResponse response, HauntOpsDbContext db, CancellationToken ct) =>
        {
            var userId = principal.GetUserId();
            // Access first, so another project's incident ids cannot be probed through validation answers.
            if (!await IncidentVisible(db, id, userId, ct)) return Results.NotFound();
            if (!ListQuery.TryParse(skip, take, sort, dir, defaultTake: MaxLogPageSize, maxTake: MaxLogPageSize, LogSorts, LogSorts[0],
                    out var list, out var problem))
                return problem!;

            var records = RecordsOf(db, id, userId);
            if (detectionRecordId is { } recordId)
            {
                // A detection record of another incident or another project answers like a missing one.
                if (!await records.AnyAsync(r => r.Id == recordId, ct)) return Results.NotFound();
                records = records.Where(r => r.Id == recordId);
            }

            // The link table has no project column: the log record must be in the caller's projects and in the same
            // project as the detection record it is linked to.
            var query = db.LogRecords.Where(l =>
                db.AccessibleProjects(userId).Any(p => p.Id == l.ProjectId) &&
                db.DetectionRecordLogs.Any(link => link.LogRecordId == l.Id &&
                    records.Any(r => r.Id == link.DetectionRecordId && r.ProjectId == l.ProjectId)));

            ListQuery.SetTotal(response, await query.CountAsync(ct));
            var rows = await list.Sort.Order(query, list.Descending)
                .Skip(list.Skip).Take(list.Take ?? MaxLogPageSize)
                .Select(l => new { l.Id, l.LoggedAt, l.Level, l.Service, l.Message, l.Origin })
                .ToListAsync(ct);
            return Results.Ok(rows.Select(l =>
                new MatchingLogRecordDto(l.Id, l.LoggedAt, DetectionLevels.Name(l.Level), l.Service, Redact(l.Message), l.Origin)));
        });
    }

    private static Task<bool> IncidentVisible(HauntOpsDbContext db, Guid incidentId, Guid userId, CancellationToken ct) =>
        db.Incidents.AnyAsync(i => i.Id == incidentId && db.AccessibleProjects(userId).Any(p => p.Id == i.ProjectId), ct);

    /// <summary>The incident's detection records, filtered by the caller's projects on the records themselves too.</summary>
    private static IQueryable<DetectionRecord> RecordsOf(HauntOpsDbContext db, Guid incidentId, Guid userId) =>
        db.DetectionRecords.Where(r => r.IncidentId == incidentId && db.AccessibleProjects(userId).Any(p => p.Id == r.ProjectId));

    /// <summary>Log text is stored as ingested, so it is redacted on every read.</summary>
    internal static string Redact(string message)
    {
        try
        {
            return SecretRedactor.Redact(message);
        }
        catch (RegexMatchTimeoutException)
        {
            return RedactionUnavailable;
        }
    }

    private static DetectionRecordDto ToDto(DetectionRecord r) => new(
        r.Id, r.IncidentId, r.Service, r.MessagePattern,
        r.WindowStart, r.WindowEnd, r.WindowMinutes, r.Threshold,
        r.RecordCount, DetectionLevels.Name(r.HighestLevel), r.FirstLoggedAt, r.LastLoggedAt,
        r.Outcome, r.FromLookBack, r.Origin, r.CreatedAt);
}
