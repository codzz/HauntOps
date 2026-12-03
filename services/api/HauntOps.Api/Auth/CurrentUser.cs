using System.Security.Claims;
using HauntOps.Domain;
using HauntOps.Infrastructure.Persistence;

namespace HauntOps.Api.Auth;

public static class CurrentUser
{
    public static Guid GetUserId(this ClaimsPrincipal user) =>
        Guid.Parse(user.FindFirstValue(ClaimTypes.NameIdentifier)
            ?? throw new InvalidOperationException("Authenticated principal has no user id."));

    /// <summary>
    /// Projects the caller is a member of. Every query on project data must start from this
    /// (or filter by an id obtained from it) so one project's data never reaches another user.
    /// </summary>
    public static IQueryable<Project> AccessibleProjects(this HauntOpsDbContext db, Guid userId) =>
        db.Projects.Where(p => db.ProjectMembers.Any(m => m.ProjectId == p.Id && m.UserId == userId));
}
