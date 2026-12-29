using System.Security.Claims;
using System.Text.Json;
using HauntOps.Api.Approvals;
using HauntOps.Api.Auth;
using HauntOps.Api.Integrations;
using HauntOps.Api.Security;
using HauntOps.Domain;
using HauntOps.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace HauntOps.Api.Projects;

/// <summary>RepositoryHost says what a self-hosted server runs ("GitLab" or "GitHubEnterprise"); other hosts need none.</summary>
public record CreateProjectRequest(string? Name, string? Description, string? RepositoryUrl, string? DefaultBranch, string? RepositoryHost = null);

/// <summary>A null field is left unchanged. An empty repository URL disconnects the repository.</summary>
public record UpdateProjectRequest(string? Name, string? Description, string? RepositoryUrl, string? DefaultBranch, bool? AutoInvestigate = null,
    string? RepositoryHost = null, int? AutoInvestigateLimit = null, bool? TwoApprovers = null);

public record ProjectDto(
    Guid Id, string Name, string? Description, string? RepositoryUrl, RepositoryKind RepositoryKind, string DefaultBranch,
    DataOrigin Origin, DateTimeOffset? LastDiscoveryAt, DateTimeOffset CreatedAt, int OpenIncidents, ProjectRole? MyRole,
    IReadOnlyList<string> Languages, bool AutoInvestigate = false, Guid? ModelProfileId = null, string? ModelProfileName = null,
    int AutoInvestigateLimit = Project.DefaultAutoInvestigateLimit, bool TwoApprovers = false);

public static class ProjectEndpoints
{
    public static void MapProjectEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/v1/projects").RequireAuthorization();

        group.MapPost("/", async (CreateProjectRequest request, ClaimsPrincipal principal, HauntOpsDbContext db, OutboundGuard guard, CancellationToken ct) =>
        {
            var errors = new Dictionary<string, string[]>();
            ValidateName(request.Name, errors);
            ValidateDescription(request.Description, errors);
            ValidateBranch(request.DefaultBranch, errors);
            var (url, kind, urlError) = await CheckRepositoryAsync(request.RepositoryUrl, request.RepositoryHost, guard, ct);
            if (urlError is not null) errors["repositoryUrl"] = [urlError];
            if (errors.Count > 0) return Results.ValidationProblem(errors);

            var project = new Project
            {
                Id = Guid.NewGuid(),
                Name = request.Name!.Trim(),
                Description = string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim(),
                RepositoryUrl = url,
                RepositoryKind = kind,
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
                        .OrderByDescending(d => d.CompletedAt).Select(d => d.Result).FirstOrDefault(),
                    ModelName = db.ModelProfiles.Where(m => m.Id == p.ModelProfileId).Select(m => m.Name).FirstOrDefault()
                })
                .ToListAsync(ct);
            return rows.Select(r => ToDto(r.Project, r.Open, r.Role, r.Discovery, r.ModelName));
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
                        .OrderByDescending(d => d.CompletedAt).Select(d => d.Result).FirstOrDefault(),
                    ModelName = db.ModelProfiles.Where(m => m.Id == p.ModelProfileId).Select(m => m.Name).FirstOrDefault()
                })
                .FirstOrDefaultAsync(ct);
            // 404 (not 403) so the existence of other projects is not revealed.
            return row is null ? Results.NotFound() : Results.Ok(ToDto(row.Project, row.Open, row.Role, row.Discovery, row.ModelName));
        });

        group.MapPatch("/{id:guid}", async (Guid id, UpdateProjectRequest request, ClaimsPrincipal principal, HauntOpsDbContext db, OutboundGuard guard,
            CancellationToken ct) =>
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
            var (url, kind, urlError) = await CheckRepositoryAsync(request.RepositoryUrl, request.RepositoryHost, guard, ct);
            if (urlError is not null) errors["repositoryUrl"] = [urlError];
            if (request.AutoInvestigateLimit is < 1 or > Project.MaxAutoInvestigateLimit)
                errors["autoInvestigateLimit"] = [$"Choose a number from 1 to {Project.MaxAutoInvestigateLimit}."];
            if (errors.Count > 0) return Results.ValidationProblem(errors);

            await using var tx = await db.Database.BeginTransactionAsync(ct);
            // Counted under the lock that removing or demoting an owner takes, so the project cannot end up with too few.
            if (request.TwoApprovers == true && await ApproverRules.LockAndCountOwnersAsync(db, id, ct) < ApproverRules.MinimumOwners)
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["twoApprovers"] = [ApproverRules.TooFewOwners] });
            var project = await db.Projects.SingleAsync(p => p.Id == id, ct);
            var changed = new List<string>();
            var requireTwo = request.TwoApprovers == true && !project.TwoApprovers;
            if (request.TwoApprovers is { } two && two != project.TwoApprovers)
            {
                project.TwoApprovers = two;
                changed.Add(two ? "twoApproversOn" : "twoApproversOff");
            }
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
            if (request.AutoInvestigateLimit is { } limit && limit != project.AutoInvestigateLimit)
            {
                project.AutoInvestigateLimit = limit;
                changed.Add("autoInvestigateLimit");
            }
            List<string> removedIntegrations = [];
            if (request.RepositoryUrl is not null && (url != project.RepositoryUrl || kind != project.RepositoryKind))
            {
                var previousUrl = project.RepositoryUrl;
                project.RepositoryUrl = url;
                project.RepositoryKind = kind;
                changed.Add("repositoryUrl");
                removedIntegrations = await ReconcileRepositoryIntegrationsAsync(db, project, previousUrl, ct);
            }
            if (changed.Count > 0)
            {
                Audit.Record(db, principal, id, "project.updated", "project", id,
                    new { changed, project.Name, project.RepositoryUrl, project.DefaultBranch, project.AutoInvestigateLimit, project.TwoApprovers, removedIntegrations });
                await db.SaveChangesAsync(ct);
            }
            // Actions already waiting follow the stricter rule. Turning it off does not loosen them.
            if (requireTwo)
                await db.Approvals.Where(a => a.ProjectId == id && a.Status == ApprovalStatus.Pending)
                    .ExecuteUpdateAsync(s => s.SetProperty(a => a.RequiredApprovals, 2), ct);
            await tx.CommitAsync(ct);

            var row = await db.Projects.Where(p => p.Id == id).Select(p => new
            {
                Project = p,
                Open = db.Incidents.Count(i => i.ProjectId == p.Id && i.Status != IncidentStatus.Resolved),
                Discovery = db.ProjectDiscoveryRecords
                    .Where(d => d.ProjectId == p.Id && d.Status == DiscoveryStatus.Completed)
                    .OrderByDescending(d => d.CompletedAt).Select(d => d.Result).FirstOrDefault(),
                ModelName = db.ModelProfiles.Where(m => m.Id == p.ModelProfileId).Select(m => m.Name).FirstOrDefault()
            }).SingleAsync(ct);
            return Results.Ok(ToDto(row.Project, row.Open, role, row.Discovery, row.ModelName));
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

    private static ProjectDto ToDto(Project p, int open, ProjectRole? role, string? discoveryResult, string? modelName = null) =>
        new(p.Id, p.Name, p.Description, p.RepositoryUrl, p.RepositoryKind, p.DefaultBranch, p.Origin, p.LastDiscoveryAt, p.CreatedAt,
            open, role, LanguagesOf(discoveryResult), p.AutoInvestigate, p.ModelProfileId, modelName, p.AutoInvestigateLimit, p.TwoApprovers);

    private static Task<ProjectRole?> RoleOf(HauntOpsDbContext db, Guid projectId, Guid userId, CancellationToken ct) =>
        db.ProjectMembers.Where(m => m.ProjectId == projectId && m.UserId == userId).Select(m => (ProjectRole?)m.Role).FirstOrDefaultAsync(ct);

    /// <summary>
    /// The GitHub integration reads the project's repository. When the repository changes it follows the new one and
    /// must be tested again; when the project no longer uses GitHub its stored token is removed.
    /// </summary>
    /// <summary>Normalises the URL and, for a host the owner typed in, checks that it may be reached.</summary>
    private static async Task<(string? Url, RepositoryKind Kind, string? Error)> CheckRepositoryAsync(string? input, string? host,
        OutboundGuard guard, CancellationToken ct)
    {
        var (url, kind, error) = RepositoryUrls.Normalize(input, host);
        if (error is null && url is not null && RepositoryUrls.IsSelfHosted(url, kind) && await guard.CheckAsync(new Uri(url), ct) is { } refused)
            return (null, RepositoryKind.None, refused);
        return (url, kind, error);
    }

    /// <summary>
    /// After the repository changes, a credential stays and follows the new repository only when the repository is still on
    /// the same server (scheme, host and port). Otherwise it is removed: a token must never be sent to a server other than the
    /// one it was entered for. Returns the kinds removed, for the audit trail.
    /// </summary>
    private static async Task<List<string>> ReconcileRepositoryIntegrationsAsync(HauntOpsDbContext db, Project project, string? previousUrl,
        CancellationToken ct)
    {
        var removed = new List<string>();
        var sameServer = Origin(previousUrl) is { } before && before == Origin(project.RepositoryUrl);
        var rows = await db.Integrations.Where(i => i.ProjectId == project.Id &&
            (i.Kind == IntegrationKind.GitHub || i.Kind == IntegrationKind.GitLab || i.Kind == IntegrationKind.AzureDevOps
             || i.Kind == IntegrationKind.GitHubActions || i.Kind == IntegrationKind.GitLabCi || i.Kind == IntegrationKind.AzurePipelines)).ToListAsync(ct);
        foreach (var row in rows)
        {
            if (DeploymentSettings.HostKind(row.Kind) is not null)
            {
                // CI/CD history of a repository host goes with the host: another server or host removes it.
                if (!sameServer || !DeploymentSettings.MatchesRepository(row.Kind, project.RepositoryKind))
                {
                    db.Integrations.Remove(row);
                    removed.Add(row.Kind.ToString());
                }
                else
                {
                    row.Status = IntegrationStatus.NotTested;
                    row.LastCheckedAt = null;
                    row.LastCheckResult = null;
                    row.UpdatedAt = DateTimeOffset.UtcNow;
                }
                continue;
            }
            object? config = row.Kind switch
            {
                IntegrationKind.GitHub when ConnectionTester.ParseGitHubRepository(project.RepositoryUrl, project.RepositoryKind) is var (owner, repo)
                    => new { repository = $"{owner}/{repo}", apiBase = SameHostApiBase(row.Config, project) },
                IntegrationKind.GitLab when project.RepositoryKind == RepositoryKind.GitLab && ConnectionTester.ParseGitLabRepository(project.RepositoryUrl) is var (baseUrl, path)
                    => new { repository = path, baseUrl },
                IntegrationKind.AzureDevOps when project.RepositoryKind == RepositoryKind.AzureDevOps && ConnectionTester.ParseAzureRepository(project.RepositoryUrl) is var (org, p, repo)
                    => new { organization = org, project = p, repository = repo },
                _ => null
            };
            if (config is null || !sameServer)
            {
                db.Integrations.Remove(row);
                removed.Add(row.Kind.ToString());
                continue;
            }
            row.Config = JsonSerializer.Serialize(config);
            row.Status = IntegrationStatus.NotTested;
            row.LastCheckedAt = null;
            row.LastCheckResult = null;
            row.UpdatedAt = DateTimeOffset.UtcNow;
        }
        return removed;
    }

    private static string? Origin(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.GetLeftPart(UriPartial.Authority).ToLowerInvariant() : null;

    // A GitHub Enterprise API address stays only while the repository is on the same server.
    private static string? SameHostApiBase(string config, Project project)
    {
        if (project.RepositoryKind != RepositoryKind.GitHubEnterprise) return null;
        using var doc = JsonDocument.Parse(config);
        if (!doc.RootElement.TryGetProperty("apiBase", out var api) || api.GetString() is not { Length: > 0 } apiBase) return null;
        var repoHost = new Uri(project.RepositoryUrl!).Host;
        // The repository's own server, or its api. subdomain (GitHub Enterprise Cloud with data residency).
        return Uri.TryCreate(apiBase, UriKind.Absolute, out var a)
               && (string.Equals(a.Host, repoHost, StringComparison.OrdinalIgnoreCase) || string.Equals(a.Host, "api." + repoHost, StringComparison.OrdinalIgnoreCase))
            ? apiBase : null;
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
