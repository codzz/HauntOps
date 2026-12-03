using System.Security.Claims;
using HauntOps.Api.Auth;
using HauntOps.Domain;
using HauntOps.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace HauntOps.Api.Incidents;

public record CreateIncidentRequest(
    Guid? ProjectId, string? Title, string? Description, IncidentSeverity? Severity, DateTimeOffset? OccurredAt);

public record IncidentDto(
    Guid Id, Guid ProjectId, string ProjectName, string Title, string Description, IncidentSeverity Severity,
    IncidentStatus Status, string Source, DataOrigin Origin, DateTimeOffset? OccurredAt, DateTimeOffset CreatedAt);

public record IncidentListDto(int Total, IReadOnlyList<IncidentDto> Items);

public static class IncidentEndpoints
{
    private const int MaxPageSize = 100;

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

            var incident = new Incident
            {
                Id = Guid.NewGuid(),
                ProjectId = project.Id,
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
            return Results.Created($"/api/v1/incidents/{incident.Id}", ToDto(incident, project.Name));
        });

        group.MapGet("/", async (
            ClaimsPrincipal principal, HauntOpsDbContext db, CancellationToken ct,
            Guid? projectId, IncidentStatus? status, IncidentSeverity? severity, string? q, int? skip, int? take) =>
        {
            var userId = principal.GetUserId();
            var query = db.Incidents
                .Where(i => db.AccessibleProjects(userId).Any(p => p.Id == i.ProjectId));

            if (projectId is not null) query = query.Where(i => i.ProjectId == projectId);
            if (status is not null) query = query.Where(i => i.Status == status);
            if (severity is not null) query = query.Where(i => i.Severity == severity);
            if (!string.IsNullOrWhiteSpace(q))
            {
                var pattern = "%" + EscapeLike(q.Trim()[..Math.Min(q.Trim().Length, 200)]) + "%";
                query = query.Where(i => EF.Functions.ILike(i.Title, pattern, "\\") || EF.Functions.ILike(i.Description, pattern, "\\"));
            }

            var total = await query.CountAsync(ct);
            var rows = await query
                .OrderByDescending(i => i.CreatedAt)
                .Skip(Math.Max(0, skip ?? 0))
                .Take(Math.Clamp(take ?? 50, 1, MaxPageSize))
                .Select(i => new { Incident = i, ProjectName = db.Projects.Where(p => p.Id == i.ProjectId).Select(p => p.Name).First() })
                .ToListAsync(ct);
            return new IncidentListDto(total, rows.Select(r => ToDto(r.Incident, r.ProjectName)).ToList());
        });

        group.MapGet("/{id:guid}", async (Guid id, ClaimsPrincipal principal, HauntOpsDbContext db, CancellationToken ct) =>
        {
            var userId = principal.GetUserId();
            var row = await db.Incidents
                .Where(i => i.Id == id && db.AccessibleProjects(userId).Any(p => p.Id == i.ProjectId))
                .Select(i => new { Incident = i, ProjectName = db.Projects.Where(p => p.Id == i.ProjectId).Select(p => p.Name).First() })
                .FirstOrDefaultAsync(ct);
            return row is null ? Results.NotFound() : Results.Ok(ToDto(row.Incident, row.ProjectName));
        });

        app.MapGet("/api/v1/dashboard", async (ClaimsPrincipal principal, HauntOpsDbContext db, CancellationToken ct) =>
        {
            var userId = principal.GetUserId();
            var incidents = db.Incidents.Where(i => db.AccessibleProjects(userId).Any(p => p.Id == i.ProjectId));
            var open = await incidents.CountAsync(i => i.Status == IncidentStatus.Open, ct);
            var investigating = await incidents.CountAsync(i => i.Status == IncidentStatus.Investigating, ct);
            var critical = await incidents.CountAsync(i =>
                i.Status != IncidentStatus.Resolved && (i.Severity == IncidentSeverity.High || i.Severity == IncidentSeverity.Critical), ct);
            var recent = await incidents.OrderByDescending(i => i.CreatedAt).Take(5)
                .Select(i => new { Incident = i, ProjectName = db.Projects.Where(p => p.Id == i.ProjectId).Select(p => p.Name).First() })
                .ToListAsync(ct);
            var recentlyResolved = await incidents.Where(i => i.Status == IncidentStatus.Resolved)
                .OrderByDescending(i => i.CreatedAt).Take(5)
                .Select(i => new { Incident = i, ProjectName = db.Projects.Where(p => p.Id == i.ProjectId).Select(p => p.Name).First() })
                .ToListAsync(ct);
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
            return new
            {
                projects,
                open,
                investigating,
                criticalOrHigh = critical,
                recentIncidents = recent.Select(r => ToDto(r.Incident, r.ProjectName)),
                recentlyResolved = recentlyResolved.Select(r => ToDto(r.Incident, r.ProjectName)),
                recentEvents
            };
        }).RequireAuthorization();
    }

    private static IncidentDto ToDto(Incident i, string projectName) =>
        new(i.Id, i.ProjectId, projectName, i.Title, i.Description, i.Severity, i.Status, i.Source, i.Origin, i.OccurredAt, i.CreatedAt);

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
