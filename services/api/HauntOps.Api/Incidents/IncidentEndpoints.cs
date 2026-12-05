using System.Security.Claims;
using System.Text.Json;
using HauntOps.Api.Auth;
using HauntOps.Api.Investigations;
using HauntOps.Domain;
using HauntOps.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace HauntOps.Api.Incidents;

public record CreateIncidentRequest(
    Guid? ProjectId, string? Title, string? Description, IncidentSeverity? Severity, DateTimeOffset? OccurredAt, Guid? ServiceId);

/// <summary>
/// Partial update. Status may be set to Resolved (a resolution note is required) or Open (reopen).
/// Investigating is set only by starting an investigation. Set ClearService to remove the service link.
/// </summary>
public record UpdateIncidentRequest(
    IncidentStatus? Status, string? ResolutionNote, IncidentSeverity? Severity, Guid? ServiceId, bool ClearService);

public record IncidentDto(
    Guid Id, Guid ProjectId, string ProjectName, string Title, string Description, IncidentSeverity Severity,
    IncidentStatus Status, string Source, DataOrigin Origin, DateTimeOffset? OccurredAt, DateTimeOffset CreatedAt,
    Guid? ServiceId, string? ServiceName, DateTimeOffset? ResolvedAt, string? ResolutionNote);

public record IncidentListDto(int Total, IReadOnlyList<IncidentDto> Items);

public static class IncidentEndpoints
{
    private const int MaxPageSize = 100;
    private const int MaxResolutionNote = 4000;
    private const int TrendDays = 30;
    private const int TopProjects = 6;

    private sealed record Row(Incident Incident, string ProjectName, string? ServiceName);

    private static IQueryable<Row> WithNames(HauntOpsDbContext db, IQueryable<Incident> incidents) =>
        incidents.Select(i => new Row(
            i,
            db.Projects.Where(p => p.Id == i.ProjectId).Select(p => p.Name).First(),
            db.ProjectServices.Where(s => s.Id == i.ServiceId).Select(s => s.Name).FirstOrDefault()));

    public static void MapIncidentEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/v1/incidents").RequireAuthorization();

        group.MapPost("/", async (CreateIncidentRequest request, ClaimsPrincipal principal, HauntOpsDbContext db, CancellationToken ct) =>
        {
            var errors = Validate(request);
            if (errors.Count > 0) return Results.ValidationProblem(errors);

            var userId = principal.GetUserId();
            var project = await db.AccessibleProjects(userId).FirstOrDefaultAsync(p => p.Id == request.ProjectId, ct);
            if (project is null) return Results.NotFound(); // also covers projects the caller cannot access

            string? serviceName = null;
            if (request.ServiceId is { } serviceId)
            {
                serviceName = await db.ProjectServices.Where(s => s.Id == serviceId && s.ProjectId == project.Id).Select(s => s.Name).FirstOrDefaultAsync(ct);
                if (serviceName is null)
                    return Results.ValidationProblem(new Dictionary<string, string[]> { ["serviceId"] = ["The service does not belong to this project."] });
            }

            var incident = new Incident
            {
                Id = Guid.NewGuid(),
                ProjectId = project.Id,
                ServiceId = request.ServiceId,
                Title = request.Title!.Trim(),
                Description = request.Description!.Trim(),
                Severity = request.Severity!.Value,
                Status = IncidentStatus.Open,
                Source = "manual",
                Origin = DataOrigin.Live,
                OccurredAt = request.OccurredAt,
                CreatedAt = DateTimeOffset.UtcNow
            };
            db.Incidents.Add(incident);
            await db.SaveChangesAsync(ct);
            return Results.Created($"/api/v1/incidents/{incident.Id}", ToDto(new Row(incident, project.Name, serviceName)));
        });

        group.MapGet("/", async (
            ClaimsPrincipal principal, HauntOpsDbContext db, CancellationToken ct,
            Guid? projectId, Guid? serviceId, IncidentStatus? status, IncidentSeverity? severity, string? q, int? skip, int? take,
            string? sort, string? dir) =>
        {
            var sorts = IncidentListSort.Options(db);
            if (!Lists.ListQuery.TryParse(skip, take, sort, dir, defaultTake: 50, maxTake: MaxPageSize, sorts, sorts[0], out var list, out var problem))
                return problem!;

            var userId = principal.GetUserId();
            var query = db.Incidents.Where(i => db.AccessibleProjects(userId).Any(p => p.Id == i.ProjectId));

            if (projectId is not null) query = query.Where(i => i.ProjectId == projectId);
            if (serviceId is not null) query = query.Where(i => i.ServiceId == serviceId);
            if (status is not null) query = query.Where(i => i.Status == status);
            if (severity is not null) query = query.Where(i => i.Severity == severity);
            if (!string.IsNullOrWhiteSpace(q))
            {
                var pattern = "%" + EscapeLike(q.Trim()[..Math.Min(q.Trim().Length, 200)]) + "%";
                query = query.Where(i => EF.Functions.ILike(i.Title, pattern, "\\") || EF.Functions.ILike(i.Description, pattern, "\\"));
            }

            var total = await query.CountAsync(ct);
            var rows = await WithNames(db, list.Sort.Order(query, list.Descending)
                    .Skip(list.Skip)
                    .Take(list.Take ?? MaxPageSize))
                .ToListAsync(ct);
            return Results.Ok(new IncidentListDto(total, rows.Select(ToDto).ToList()));
        });

        group.MapGet("/{id:guid}", async (Guid id, ClaimsPrincipal principal, HauntOpsDbContext db, CancellationToken ct) =>
        {
            var userId = principal.GetUserId();
            var row = await WithNames(db, db.Incidents.Where(i => i.Id == id && db.AccessibleProjects(userId).Any(p => p.Id == i.ProjectId)))
                .FirstOrDefaultAsync(ct);
            return row is null ? Results.NotFound() : Results.Ok(ToDto(row));
        });

        group.MapPatch("/{id:guid}", async (Guid id, UpdateIncidentRequest request, ClaimsPrincipal principal, HauntOpsDbContext db, CancellationToken ct) =>
        {
            var userId = principal.GetUserId();
            var incident = await db.Incidents.FirstOrDefaultAsync(i => i.Id == id && db.AccessibleProjects(userId).Any(p => p.Id == i.ProjectId), ct);
            if (incident is null) return Results.NotFound();

            var errors = new Dictionary<string, string[]>();
            if (request.Severity is { } sev && !Enum.IsDefined(sev)) errors["severity"] = ["Severity must be Low, Medium, High or Critical."];
            if (request.Status is { } st && st is not (IncidentStatus.Resolved or IncidentStatus.Open))
                errors["status"] = ["Status can be set to Resolved or Open. Investigating is set by starting an investigation."];
            if (request.Status == IncidentStatus.Resolved && incident.Status != IncidentStatus.Resolved)
            {
                if (string.IsNullOrWhiteSpace(request.ResolutionNote)) errors["resolutionNote"] = ["A resolution note is required to resolve an incident."];
                else if (request.ResolutionNote.Length > MaxResolutionNote) errors["resolutionNote"] = [$"The resolution note must be {MaxResolutionNote} characters or fewer."];
            }
            if (request.ServiceId is { } serviceId &&
                !await db.ProjectServices.AnyAsync(s => s.Id == serviceId && s.ProjectId == incident.ProjectId, ct))
                errors["serviceId"] = ["The service does not belong to this incident's project."];
            if (errors.Count > 0) return Results.ValidationProblem(errors);

            var now = DateTimeOffset.UtcNow;
            if (request.Severity is { } severity) incident.Severity = severity;
            if (request.ClearService) incident.ServiceId = null;
            else if (request.ServiceId is { } newService) incident.ServiceId = newService;

            string? eventType = null;
            object? eventPayload = null;
            if (request.Status == IncidentStatus.Resolved && incident.Status != IncidentStatus.Resolved)
            {
                incident.Status = IncidentStatus.Resolved;
                incident.ResolvedAt = now;
                incident.ResolutionNote = request.ResolutionNote!.Trim();
                eventType = "incident.resolved";
                eventPayload = new { resolvedBy = userId, note = incident.ResolutionNote };
            }
            else if (request.Status == IncidentStatus.Open && incident.Status == IncidentStatus.Resolved)
            {
                incident.Status = IncidentStatus.Open;
                incident.ResolvedAt = null;
                incident.ResolutionNote = null;
                eventType = "incident.reopened";
                eventPayload = new { reopenedBy = userId };
            }

            if (eventType is not null)
            {
                // The status change and its history event are committed together.
                var evt = new IncidentEvent
                {
                    Id = Guid.NewGuid(), ProjectId = incident.ProjectId, IncidentId = incident.Id, InvestigationId = null,
                    Type = eventType, Payload = JsonSerializer.Serialize(eventPayload), Origin = DataOrigin.Live, CreatedAt = now
                };
                db.IncidentEvents.Add(evt);
                db.OutboxMessages.Add(OutboxMessages.ForEvent(evt, now));
            }
            await db.SaveChangesAsync(ct);

            var row = await WithNames(db, db.Incidents.Where(i => i.Id == incident.Id)).FirstAsync(ct);
            return Results.Ok(ToDto(row));
        });

        app.MapGet("/api/v1/dashboard", async (ClaimsPrincipal principal, HauntOpsDbContext db, CancellationToken ct) =>
        {
            var userId = principal.GetUserId();
            var incidents = db.Incidents.Where(i => db.AccessibleProjects(userId).Any(p => p.Id == i.ProjectId));
            var open = await incidents.CountAsync(i => i.Status == IncidentStatus.Open, ct);
            var investigating = await incidents.CountAsync(i => i.Status == IncidentStatus.Investigating, ct);
            var critical = await incidents.CountAsync(i =>
                i.Status != IncidentStatus.Resolved && (i.Severity == IncidentSeverity.High || i.Severity == IncidentSeverity.Critical), ct);
            var recent = await WithNames(db, incidents.OrderByDescending(i => i.CreatedAt).Take(5)).ToListAsync(ct);
            var recentlyResolved = await WithNames(db, incidents.Where(i => i.Status == IncidentStatus.Resolved)
                // ResolvedAt is null for incidents resolved before it was recorded; PostgreSQL sorts NULLs first when descending.
                .OrderByDescending(i => i.ResolvedAt ?? i.CreatedAt).Take(5)).ToListAsync(ct);
            var projects = await db.AccessibleProjects(userId).CountAsync(ct);
            // Real persisted investigation events only. Nothing is shown when nothing has happened.
            var recentEvents = await db.IncidentEvents
                .Where(e => e.InvestigationId != null && db.AccessibleProjects(userId).Any(p => p.Id == e.ProjectId))
                .OrderByDescending(e => e.Sequence)
                .Take(10)
                .Select(e => new
                {
                    e.Id, e.Sequence, e.Type, e.IncidentId, e.InvestigationId, e.Origin, e.CreatedAt,
                    IncidentTitle = db.Incidents.Where(i => i.Id == e.IncidentId).Select(i => i.Title).First()
                })
                .ToListAsync(ct);

            // Trends over the last TrendDays UTC days, today included. Only timestamps are read; they are bucketed here.
            var today = DateTime.UtcNow.Date;
            var since = new DateTimeOffset(today.AddDays(-(TrendDays - 1)), TimeSpan.Zero);
            var created = await incidents.Where(i => i.CreatedAt >= since).Select(i => i.CreatedAt).ToListAsync(ct);
            // Incidents resolved before ResolvedAt was recorded have no resolution time and are not counted.
            var resolved = await incidents.Where(i => i.ResolvedAt != null && i.ResolvedAt >= since).Select(i => i.ResolvedAt!.Value).ToListAsync(ct);
            var createdByDay = created.GroupBy(t => t.UtcDateTime.Date).ToDictionary(g => g.Key, g => g.Count());
            var resolvedByDay = resolved.GroupBy(t => t.UtcDateTime.Date).ToDictionary(g => g.Key, g => g.Count());
            var daily = Enumerable.Range(0, TrendDays)
                .Select(n => today.AddDays(n - (TrendDays - 1)))
                .Select(d => new
                {
                    date = DateOnly.FromDateTime(d),
                    created = createdByDay.GetValueOrDefault(d),
                    resolved = resolvedByDay.GetValueOrDefault(d)
                })
                .ToList();

            var unresolved = incidents.Where(i => i.Status != IncidentStatus.Resolved);
            var severityCounts = await unresolved.GroupBy(i => i.Severity)
                .Select(g => new { Severity = g.Key, Count = g.Count() })
                .ToDictionaryAsync(x => x.Severity, x => x.Count, ct);
            var unresolvedBySeverity = Enum.GetValues<IncidentSeverity>()
                .Select(s => new { severity = s.ToString(), count = severityCounts.GetValueOrDefault(s) });

            var projectCounts = await unresolved.GroupBy(i => i.ProjectId)
                .Select(g => new { ProjectId = g.Key, Count = g.Count() })
                .OrderByDescending(x => x.Count)
                .Take(TopProjects)
                .ToListAsync(ct);
            var projectIds = projectCounts.Select(x => x.ProjectId).ToList();
            var projectNames = await db.AccessibleProjects(userId).Where(p => projectIds.Contains(p.Id))
                .Select(p => new { p.Id, p.Name, p.Origin })
                .ToDictionaryAsync(p => p.Id, ct);
            var unresolvedByProject = projectCounts
                .Where(x => projectNames.ContainsKey(x.ProjectId))
                .Select(x => new { projectId = x.ProjectId, name = projectNames[x.ProjectId].Name, origin = projectNames[x.ProjectId].Origin, count = x.Count });

            // The charts aggregate every accessible incident, so they say when demo records are among them.
            var includesDemo = await incidents.AnyAsync(i => i.Origin != DataOrigin.Live, ct);

            return new
            {
                projects,
                open,
                investigating,
                criticalOrHigh = critical,
                recentIncidents = recent.Select(ToDto),
                recentlyResolved = recentlyResolved.Select(ToDto),
                recentEvents,
                trends = new { days = TrendDays, daily, unresolvedBySeverity, unresolvedByProject, includesDemo }
            };
        }).RequireAuthorization();
    }

    private static IncidentDto ToDto(Row r)
    {
        var i = r.Incident;
        return new(i.Id, i.ProjectId, r.ProjectName, i.Title, i.Description, i.Severity, i.Status, i.Source, i.Origin,
            i.OccurredAt, i.CreatedAt, i.ServiceId, r.ServiceName, i.ResolvedAt, i.ResolutionNote);
    }

    private static string EscapeLike(string s) => s.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");

    private static Dictionary<string, string[]> Validate(CreateIncidentRequest r)
    {
        var errors = new Dictionary<string, string[]>();
        if (r.ProjectId is null || r.ProjectId == Guid.Empty) errors["projectId"] = ["Project is required."];
        if (string.IsNullOrWhiteSpace(r.Title)) errors["title"] = ["Title is required."];
        else if (r.Title.Trim().Length > 300) errors["title"] = ["Title must be 300 characters or fewer."];
        if (string.IsNullOrWhiteSpace(r.Description)) errors["description"] = ["Description is required."];
        else if (r.Description.Length > 20000) errors["description"] = ["Description must be 20000 characters or fewer."];
        if (r.Severity is null || !Enum.IsDefined(r.Severity.Value)) errors["severity"] = ["Severity must be Low, Medium, High or Critical."];
        if (r.OccurredAt is { } occurred && (occurred > DateTimeOffset.UtcNow.AddMinutes(5) || occurred < DateTimeOffset.UtcNow.AddYears(-10)))
            errors["occurredAt"] = ["Start time must not be in the future or more than 10 years ago."];
        return errors;
    }
}
