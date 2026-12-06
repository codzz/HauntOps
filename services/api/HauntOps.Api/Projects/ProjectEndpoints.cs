using System.Security.Claims;
using System.Text.Json;
using HauntOps.Api.Approvals;
using HauntOps.Api.Auth;
using HauntOps.Api.Integrations;
using HauntOps.Domain;
using HauntOps.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace HauntOps.Api.Projects;

public record CreateProjectRequest(string? Name, string? Description, string? RepositoryUrl, string? DefaultBranch);

/// <summary>A null field is left unchanged. An empty repository URL disconnects the repository.</summary>
public record UpdateProjectRequest(string? Name, string? Description, string? RepositoryUrl, string? DefaultBranch, bool? AutoInvestigate = null);

public record ProjectDto(
    Guid Id, string Name, string? Description, string? RepositoryUrl, RepositoryKind RepositoryKind, string DefaultBranch,
    DataOrigin Origin, DateTimeOffset? LastDiscoveryAt, DateTimeOffset CreatedAt, int OpenIncidents, ProjectRole? MyRole,
    IReadOnlyList<string> Languages, bool AutoInvestigate = false);

public static class ProjectEndpoints
{
    public static void MapProjectEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/v1/projects").RequireAuthorization();

        group.MapPost("/", async (CreateProjectRequest request, ClaimsPrincipal principal, HauntOpsDbContext db, CancellationToken ct) =>
        {
            var errors = new Dictionary<string, string[]>();
            ValidateName(request.Name, errors);
            ValidateDescription(request.Description, errors);
            ValidateBranch(request.DefaultBranch, errors);
            var (url, urlError) = RepositoryUrls.Normalize(request.RepositoryUrl);
            if (urlError is not null) errors["repositoryUrl"] = [urlError];
            if (errors.Count > 0) return Results.ValidationProblem(errors);

            var project = new Project
            {
                Id = Guid.NewGuid(),
                Name = request.Name!.Trim(),
                Description = string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim(),
                RepositoryUrl = url,
                RepositoryKind = RepositoryUrls.KindOf(url),
                DefaultBranch = string.IsNullOrWhiteSpace(request.DefaultBranch) ? "main" : request.DefaultBranch.Trim(),
                Origin = DataOrigin.Live,
                CreatedAt = DateTimeOffset.UtcNow
            };
            db.Projects.Add(project);
            db.ProjectMembers.Add(new ProjectMember { ProjectId = project.Id, UserId = principal.GetUserId(), Role = ProjectRole.Owner });
            Audit.Record(db, principal, project.Id, "project.created", "project", project.Id,
                new { project.Name, project.RepositoryUrl, project.DefaultBranch });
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

        group.MapPatch("/{id:guid}", async (Guid id, UpdateProjectRequest request, ClaimsPrincipal principal, HauntOpsDbContext db, CancellationToken ct) =>
        {
            var userId = principal.GetUserId();
            var role = await RoleOf(db, id, userId, ct);
            if (role is null) return Results.NotFound();
            if (role != ProjectRole.Owner) return Results.Problem("Only project owners can change project settings.", statusCode: StatusCodes.Status403Forbidden);

            var errors = new Dictionary<string, string[]>();
            if (request.Name is not null) ValidateName(request.Name, errors);
            ValidateDescription(request.Description, errors);
            if (request.DefaultBranch is not null && string.IsNullOrWhiteSpace(request.DefaultBranch)) errors["defaultBranch"] = ["Branch name cannot be empty."];
            ValidateBranch(request.DefaultBranch, errors);
            var (url, urlError) = RepositoryUrls.Normalize(request.RepositoryUrl);
            if (urlError is not null) errors["repositoryUrl"] = [urlError];
            if (errors.Count > 0) return Results.ValidationProblem(errors);

            var project = await db.Projects.SingleAsync(p => p.Id == id, ct);
            var changed = new List<string>();
            if (request.Name is not null && request.Name.Trim() != project.Name) { project.Name = request.Name.Trim(); changed.Add("name"); }
            if (request.Description is not null)
            {
                var description = string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim();
                if (description != project.Description) { project.Description = description; changed.Add("description"); }
            }
            if (request.DefaultBranch is not null && request.DefaultBranch.Trim() != project.DefaultBranch)
            {
                project.DefaultBranch = request.DefaultBranch.Trim();
                changed.Add("defaultBranch");
            }
            if (request.AutoInvestigate is { } auto && auto != project.AutoInvestigate)
            {
                project.AutoInvestigate = auto;
                project.AutoInvestigateSince = auto ? DateTimeOffset.UtcNow : null;
                project.AutoInvestigateBy = auto ? userId : null;
                changed.Add(auto ? "autoInvestigateOn" : "autoInvestigateOff");
            }
            if (request.RepositoryUrl is not null && url != project.RepositoryUrl)
            {
                project.RepositoryUrl = url;
                project.RepositoryKind = RepositoryUrls.KindOf(url);
                changed.Add("repositoryUrl");
                await ReconcileGitHubAsync(db, project, ct);
            }
            if (changed.Count > 0)
            {
                Audit.Record(db, principal, id, "project.updated", "project", id,
                    new { changed, project.Name, project.RepositoryUrl, project.DefaultBranch });
                await db.SaveChangesAsync(ct);
            }

            var row = await db.Projects.Where(p => p.Id == id).Select(p => new
            {
                Project = p,
                Open = db.Incidents.Count(i => i.ProjectId == p.Id && i.Status != IncidentStatus.Resolved),
                Discovery = db.ProjectDiscoveryRecords
                    .Where(d => d.ProjectId == p.Id && d.Status == DiscoveryStatus.Completed)
                    .OrderByDescending(d => d.CompletedAt).Select(d => d.Result).FirstOrDefault()
            }).SingleAsync(ct);
            return Results.Ok(ToDto(row.Project, row.Open, role, row.Discovery));
        }).RequireRateLimiting("actions");

        group.MapDelete("/{id:guid}", async (Guid id, ClaimsPrincipal principal, HauntOpsDbContext db, CancellationToken ct) =>
        {
            var role = await RoleOf(db, id, principal.GetUserId(), ct);
            if (role is null) return Results.NotFound();
            if (role != ProjectRole.Owner) return Results.Problem("Only project owners can delete a project.", statusCode: StatusCodes.Status403Forbidden);

            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var name = await db.Projects.Where(p => p.Id == id).Select(p => p.Name).SingleAsync(ct);
            // Everything that belongs to the project cascades. The audit trail has no foreign key, so this entry outlives it.
            await db.Projects.Where(p => p.Id == id).ExecuteDeleteAsync(ct);
            Audit.Record(db, principal, id, "project.deleted", "project", id, new { name });
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return Results.NoContent();
        }).RequireRateLimiting("actions");
    }

    private static ProjectDto ToDto(Project p, int open, ProjectRole? role, string? discoveryResult) =>
        new(p.Id, p.Name, p.Description, p.RepositoryUrl, p.RepositoryKind, p.DefaultBranch, p.Origin, p.LastDiscoveryAt, p.CreatedAt,
            open, role, LanguagesOf(discoveryResult), p.AutoInvestigate);

    private static Task<ProjectRole?> RoleOf(HauntOpsDbContext db, Guid projectId, Guid userId, CancellationToken ct) =>
        db.ProjectMembers.Where(m => m.ProjectId == projectId && m.UserId == userId).Select(m => (ProjectRole?)m.Role).FirstOrDefaultAsync(ct);

    /// <summary>
    /// The GitHub integration reads the project's repository. When the repository changes it follows the new one and
    /// must be tested again; when the project no longer uses GitHub its stored token is removed.
    /// </summary>
    private static async Task ReconcileGitHubAsync(HauntOpsDbContext db, Project project, CancellationToken ct)
    {
        var github = await db.Integrations.FirstOrDefaultAsync(i => i.ProjectId == project.Id && i.Kind == IntegrationKind.GitHub, ct);
        if (github is null) return;
        if (ConnectionTester.ParseGitHubRepository(project.RepositoryUrl) is not var (owner, repo))
        {
            db.Integrations.Remove(github);
            return;
        }
        github.Config = JsonSerializer.Serialize(new { repository = $"{owner}/{repo}" });
        github.Status = IntegrationStatus.NotTested;
        github.LastCheckedAt = null;
        github.LastCheckResult = null;
        github.UpdatedAt = DateTimeOffset.UtcNow;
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

    private static void ValidateName(string? name, Dictionary<string, string[]> errors)
    {
        if (string.IsNullOrWhiteSpace(name)) errors["name"] = ["Name is required."];
        else if (name.Trim().Length > 200) errors["name"] = ["Name must be 200 characters or fewer."];
    }

    private static void ValidateDescription(string? description, Dictionary<string, string[]> errors)
    {
        if (description is { Length: > 4000 }) errors["description"] = ["Description must be 4000 characters or fewer."];
    }

    private static void ValidateBranch(string? branch, Dictionary<string, string[]> errors)
    {
        if (branch is { Length: > 200 }) errors["defaultBranch"] = ["Branch name must be 200 characters or fewer."];
        else if (branch is not null && branch.Trim().Any(char.IsWhiteSpace)) errors["defaultBranch"] = ["Branch name cannot contain spaces."];
    }
}
