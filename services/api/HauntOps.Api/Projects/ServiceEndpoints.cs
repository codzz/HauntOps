using System.Security.Claims;
using HauntOps.Api.Approvals;
using HauntOps.Api.Auth;
using HauntOps.Domain;
using HauntOps.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace HauntOps.Api.Projects;

public record CreateServiceRequest(string? Name, string? Language, string? Framework, string? Path);
public record ServiceDto(Guid Id, Guid ProjectId, string Name, string? Language, string? Framework, string? Path, IReadOnlyList<string> PreviousNames);

/// <summary>Services that make up a project. Members can list them; owners add and remove them.</summary>
public static class ServiceEndpoints
{
    private const int MaxPreviousNames = 20;

    public static void MapServiceEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/v1/projects/{id:guid}/services").RequireAuthorization();

        group.MapGet("/", async (Guid id, ClaimsPrincipal principal, HauntOpsDbContext db, CancellationToken ct) =>
        {
            if (!await db.AccessibleProjects(principal.GetUserId()).AnyAsync(p => p.Id == id, ct)) return Results.NotFound();
            var services = await db.ProjectServices.Where(s => s.ProjectId == id).OrderBy(s => s.Name).ToListAsync(ct);
            return Results.Ok(services.Select(ToDto));
        });

        group.MapPost("/", async (Guid id, CreateServiceRequest request, ClaimsPrincipal principal, HauntOpsDbContext db, CancellationToken ct) =>
        {
            var role = await RoleOf(db, id, principal.GetUserId(), ct);
            if (role is null) return Results.NotFound();
            if (role != ProjectRole.Owner) return Results.Problem("Only project owners can manage services.", statusCode: StatusCodes.Status403Forbidden);

            var errors = new Dictionary<string, string[]>();
            if (string.IsNullOrWhiteSpace(request.Name)) errors["name"] = ["Name is required."];
            else if (request.Name.Trim().Length > 200) errors["name"] = ["Name must be 200 characters or fewer."];
            if (request.Language is { Length: > 100 }) errors["language"] = ["Language must be 100 characters or fewer."];
            if (request.Framework is { Length: > 100 }) errors["framework"] = ["Framework must be 100 characters or fewer."];
            if (request.Path is { Length: > 500 }) errors["path"] = ["Path must be 500 characters or fewer."];
            if (errors.Count > 0) return Results.ValidationProblem(errors);

            var service = new ProjectService
            {
                Id = Guid.NewGuid(), ProjectId = id, Name = request.Name!.Trim(),
                Language = Blank(request.Language), Framework = Blank(request.Framework), Path = Blank(request.Path)
            };
            db.ProjectServices.Add(service);
            // A new service with an old name of another service takes that name over.
            var previous = await db.ProjectServices.Where(s => s.ProjectId == id && s.PreviousNames.Contains(service.Name)).ToListAsync(ct);
            foreach (var other in previous) other.PreviousNames = [.. other.PreviousNames.Where(n => n != service.Name)];
            Audit.Record(db, principal, id, "service.added", "service", service.Id, new { service.Name });
            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
            {
                return Results.Problem("This project already has a service with that name.", statusCode: StatusCodes.Status409Conflict);
            }
            return Results.Created($"/api/v1/projects/{id}/services/{service.Id}", ToDto(service));
        });

        // Owners rename a service or change its language, framework or path. Null fields stay as they are.
        group.MapPatch("/{serviceId:guid}", async (Guid id, Guid serviceId, CreateServiceRequest request, ClaimsPrincipal principal,
            HauntOpsDbContext db, CancellationToken ct) =>
        {
            var role = await RoleOf(db, id, principal.GetUserId(), ct);
            if (role is null) return Results.NotFound();
            if (role != ProjectRole.Owner) return Results.Problem("Only project owners can manage services.", statusCode: StatusCodes.Status403Forbidden);
            var service = await db.ProjectServices.FirstOrDefaultAsync(s => s.Id == serviceId && s.ProjectId == id, ct);
            if (service is null) return Results.NotFound();

            var errors = new Dictionary<string, string[]>();
            if (request.Name is not null && string.IsNullOrWhiteSpace(request.Name)) errors["name"] = ["Name is required."];
            else if (request.Name is { } n && n.Trim().Length > 200) errors["name"] = ["Name must be 200 characters or fewer."];
            if (request.Language is { Length: > 100 }) errors["language"] = ["Language must be 100 characters or fewer."];
            if (request.Framework is { Length: > 100 }) errors["framework"] = ["Framework must be 100 characters or fewer."];
            if (request.Path is { Length: > 500 }) errors["path"] = ["Path must be 500 characters or fewer."];
            if (errors.Count > 0) return Results.ValidationProblem(errors);

            var oldName = service.Name;
            if (request.Name is not null && request.Name.Trim() != service.Name)
            {
                // The old name keeps matching logs and alerts already sent under it.
                var newName = request.Name.Trim();
                service.PreviousNames = [.. service.PreviousNames.Where(n => n != oldName && n != newName), oldName];
                if (service.PreviousNames.Count > MaxPreviousNames) service.PreviousNames = service.PreviousNames[^MaxPreviousNames..];
                service.Name = newName;
                // A name now in use by this service no longer points at another one.
                var others = await db.ProjectServices.Where(s => s.ProjectId == id && s.Id != serviceId && s.PreviousNames.Contains(newName)).ToListAsync(ct);
                foreach (var other in others) other.PreviousNames = [.. other.PreviousNames.Where(n => n != newName)];
            }
            if (request.Language is not null) service.Language = Blank(request.Language);
            if (request.Framework is not null) service.Framework = Blank(request.Framework);
            if (request.Path is not null) service.Path = Blank(request.Path);
            Audit.Record(db, principal, id, "service.updated", "service", service.Id, new { oldName, service.Name, service.Language, service.Path });
            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
            {
                return Results.Problem("This project already has a service with that name.", statusCode: StatusCodes.Status409Conflict);
            }
            return Results.Ok(ToDto(service));
        }).RequireRateLimiting("actions");

        group.MapDelete("/{serviceId:guid}", async (Guid id, Guid serviceId, ClaimsPrincipal principal, HauntOpsDbContext db, CancellationToken ct) =>
        {
            var role = await RoleOf(db, id, principal.GetUserId(), ct);
            if (role is null) return Results.NotFound();
            if (role != ProjectRole.Owner) return Results.Problem("Only project owners can manage services.", statusCode: StatusCodes.Status403Forbidden);
            var service = await db.ProjectServices.FirstOrDefaultAsync(s => s.Id == serviceId && s.ProjectId == id, ct);
            if (service is null) return Results.NotFound();
            // Incidents linked to the service keep existing; their service link is cleared (ON DELETE SET NULL).
            db.ProjectServices.Remove(service);
            Audit.Record(db, principal, id, "service.removed", "service", service.Id, new { service.Name });
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });
    }

    private static string? Blank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    private static ServiceDto ToDto(ProjectService s) => new(s.Id, s.ProjectId, s.Name, s.Language, s.Framework, s.Path, s.PreviousNames);

    private static Task<ProjectRole?> RoleOf(HauntOpsDbContext db, Guid projectId, Guid userId, CancellationToken ct) =>
        db.ProjectMembers.Where(m => m.ProjectId == projectId && m.UserId == userId).Select(m => (ProjectRole?)m.Role).FirstOrDefaultAsync(ct);
}
