using System.Security.Claims;
using HauntOps.Api.Auth;
using HauntOps.Domain;
using HauntOps.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace HauntOps.Api.Projects;

public record CreateProjectRequest(string? Name, string? Description, string? RepositoryUrl, string? DefaultBranch);

public record ProjectDto(
    Guid Id, string Name, string? Description, string? RepositoryUrl, string DefaultBranch,
    DataOrigin Origin, DateTimeOffset? LastDiscoveryAt, DateTimeOffset CreatedAt, int OpenIncidents, ProjectRole? MyRole);

public static class ProjectEndpoints
{
    public static void MapProjectEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/v1/projects").RequireAuthorization();

        group.MapPost("/", async (CreateProjectRequest request, ClaimsPrincipal principal, HauntOpsDbContext db, CancellationToken ct) =>
        {
            var errors = Validate(request);
            if (errors.Count > 0) return Results.ValidationProblem(errors);

            var project = new Project
            {
                Id = Guid.NewGuid(),
                Name = request.Name!.Trim(),
                Description = string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim(),
                RepositoryUrl = string.IsNullOrWhiteSpace(request.RepositoryUrl) ? null : request.RepositoryUrl.Trim(),
                DefaultBranch = string.IsNullOrWhiteSpace(request.DefaultBranch) ? "main" : request.DefaultBranch.Trim(),
                Origin = DataOrigin.Live,
                CreatedAt = DateTimeOffset.UtcNow
            };
            db.Projects.Add(project);
            db.ProjectMembers.Add(new ProjectMember { ProjectId = project.Id, UserId = principal.GetUserId(), Role = ProjectRole.Owner });
            await db.SaveChangesAsync(ct);
            return Results.Created($"/api/v1/projects/{project.Id}", ToDto(project, 0, ProjectRole.Owner));
        });

        group.MapGet("/", async (ClaimsPrincipal principal, HauntOpsDbContext db, CancellationToken ct) =>
        {
            var userId = principal.GetUserId();
            var rows = await db.AccessibleProjects(userId)
                .OrderByDescending(p => p.CreatedAt)
                .Select(p => new
                {
                    Project = p,
                    Open = db.Incidents.Count(i => i.ProjectId == p.Id && i.Status != IncidentStatus.Resolved),
                    Role = db.ProjectMembers.Where(m => m.ProjectId == p.Id && m.UserId == userId).Select(m => (ProjectRole?)m.Role).FirstOrDefault()
                })
                .ToListAsync(ct);
            return rows.Select(r => ToDto(r.Project, r.Open, r.Role));
        });

        group.MapGet("/{id:guid}", async (Guid id, ClaimsPrincipal principal, HauntOpsDbContext db, CancellationToken ct) =>
        {
            var userId = principal.GetUserId();
            var row = await db.AccessibleProjects(userId)
                .Where(p => p.Id == id)
                .Select(p => new
                {
                    Project = p,
                    Open = db.Incidents.Count(i => i.ProjectId == p.Id && i.Status != IncidentStatus.Resolved),
                    Role = db.ProjectMembers.Where(m => m.ProjectId == p.Id && m.UserId == userId).Select(m => (ProjectRole?)m.Role).FirstOrDefault()
                })
                .FirstOrDefaultAsync(ct);
            // 404 (not 403) so the existence of other projects is not revealed.
            return row is null ? Results.NotFound() : Results.Ok(ToDto(row.Project, row.Open, row.Role));
        });
    }

    private static ProjectDto ToDto(Project p, int open, ProjectRole? role) =>
        new(p.Id, p.Name, p.Description, p.RepositoryUrl, p.DefaultBranch, p.Origin, p.LastDiscoveryAt, p.CreatedAt, open, role);

    private static Dictionary<string, string[]> Validate(CreateProjectRequest r)
    {
        var errors = new Dictionary<string, string[]>();
        if (string.IsNullOrWhiteSpace(r.Name)) errors["name"] = ["Name is required."];
        else if (r.Name.Trim().Length > 200) errors["name"] = ["Name must be 200 characters or fewer."];
        if (r.Description is { Length: > 4000 }) errors["description"] = ["Description must be 4000 characters or fewer."];
        if (!string.IsNullOrWhiteSpace(r.RepositoryUrl))
        {
            var ok = r.RepositoryUrl.Length <= 2000
                && Uri.TryCreate(r.RepositoryUrl.Trim(), UriKind.Absolute, out var uri)
                && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp);
            if (!ok) errors["repositoryUrl"] = ["Repository URL must be a valid http(s) URL."];
        }
        if (r.DefaultBranch is { Length: > 200 }) errors["defaultBranch"] = ["Branch name must be 200 characters or fewer."];
        return errors;
    }
}
