using System.Security.Claims;
using System.Text.Json;
using HauntOps.Api.Auth;
using HauntOps.Domain;
using HauntOps.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace HauntOps.Api.Projects;

public record CreateProjectRequest(string? Name, string? Description, string? RepositoryUrl, string? DefaultBranch);

public record ProjectDto(
    Guid Id, string Name, string? Description, string? RepositoryUrl, RepositoryKind RepositoryKind, string DefaultBranch,
    DataOrigin Origin, DateTimeOffset? LastDiscoveryAt, DateTimeOffset CreatedAt, int OpenIncidents, ProjectRole? MyRole,
    IReadOnlyList<string> Languages);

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
                RepositoryKind = KindOf(request.RepositoryUrl),
                DefaultBranch = string.IsNullOrWhiteSpace(request.DefaultBranch) ? "main" : request.DefaultBranch.Trim(),
                Origin = DataOrigin.Live,
                CreatedAt = DateTimeOffset.UtcNow
            };
            db.Projects.Add(project);
            db.ProjectMembers.Add(new ProjectMember { ProjectId = project.Id, UserId = principal.GetUserId(), Role = ProjectRole.Owner });
            await db.SaveChangesAsync(ct);
            return Results.Created($"/api/v1/projects/{project.Id}", ToDto(project, 0, ProjectRole.Owner, null));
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
                    Role = db.ProjectMembers.Where(m => m.ProjectId == p.Id && m.UserId == userId).Select(m => (ProjectRole?)m.Role).FirstOrDefault(),
                    Discovery = db.ProjectDiscoveryRecords
                        .Where(d => d.ProjectId == p.Id && d.Status == DiscoveryStatus.Completed)
                        .OrderByDescending(d => d.CompletedAt).Select(d => d.Result).FirstOrDefault()
                })
                .ToListAsync(ct);
            return rows.Select(r => ToDto(r.Project, r.Open, r.Role, r.Discovery));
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
                    Role = db.ProjectMembers.Where(m => m.ProjectId == p.Id && m.UserId == userId).Select(m => (ProjectRole?)m.Role).FirstOrDefault(),
                    Discovery = db.ProjectDiscoveryRecords
                        .Where(d => d.ProjectId == p.Id && d.Status == DiscoveryStatus.Completed)
                        .OrderByDescending(d => d.CompletedAt).Select(d => d.Result).FirstOrDefault()
                })
                .FirstOrDefaultAsync(ct);
            // 404 (not 403) so the existence of other projects is not revealed.
            return row is null ? Results.NotFound() : Results.Ok(ToDto(row.Project, row.Open, row.Role, row.Discovery));
        });
    }

    private static ProjectDto ToDto(Project p, int open, ProjectRole? role, string? discoveryResult) =>
        new(p.Id, p.Name, p.Description, p.RepositoryUrl, p.RepositoryKind, p.DefaultBranch, p.Origin, p.LastDiscoveryAt, p.CreatedAt,
            open, role, LanguagesOf(discoveryResult));

    /// <summary>GitHub repositories get the GitHub adapter. Any other host is stored but cannot be read yet.</summary>
    public static RepositoryKind KindOf(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return RepositoryKind.None;
        return Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri)
            && uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase)
            ? RepositoryKind.GitHub
            : RepositoryKind.Unsupported;
    }

    private static IReadOnlyList<string> LanguagesOf(string? discoveryResult)
    {
        if (discoveryResult is null) return [];
        using var doc = JsonDocument.Parse(discoveryResult);
        if (!doc.RootElement.TryGetProperty("languages", out var langs) || langs.ValueKind != JsonValueKind.Array) return [];
        return langs.EnumerateArray()
            .Select(l => l.TryGetProperty("name", out var n) ? n.GetString() : null)
            .OfType<string>().ToList();
    }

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
