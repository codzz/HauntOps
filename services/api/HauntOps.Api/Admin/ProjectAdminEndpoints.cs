using System.Security.Claims;
using HauntOps.Api.Approvals;
using HauntOps.Api.Auth;
using HauntOps.Api.Lists;
using HauntOps.Domain;
using HauntOps.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace HauntOps.Api.Admin;

public record AdminProjectOwner(Guid Id, string DisplayName);
public record AdminProjectDto(Guid Id, string Name, DataOrigin Origin, IReadOnlyList<AdminProjectOwner> Owners, int MemberCount,
    int IncidentCount, DateTimeOffset CreatedAt);
public record AddOwnerRequest(Guid? UserId);

/// <summary>
/// Administrators see every project and can give it an owner (for example when its owners left) or delete it, also
/// when they are not a member. Every action is audited on the project, so its owners see it, and installation-wide.
/// </summary>
public static class ProjectAdminEndpoints
{
    private const int MaxPageSize = 100;

    public static void MapProjectAdminEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/v1/admin/projects").RequireAdmin();

        group.MapGet("/", async (int? skip, int? take, string? q, HttpResponse response, HauntOpsDbContext db, CancellationToken ct) =>
        {
            var query = db.Projects.AsQueryable();
            if (!string.IsNullOrWhiteSpace(q))
            {
                var term = q.Trim();
                if (term.Length > 200) return Results.ValidationProblem(new Dictionary<string, string[]> { ["q"] = ["Search for at most 200 characters."] });
                query = query.Where(p => EF.Functions.ILike(p.Name, "%" + EscapeLike(term) + "%", "\\"));
            }
            var from = Math.Max(skip ?? 0, 0);
            var size = Math.Clamp(take ?? 50, 1, MaxPageSize);
            ListQuery.SetTotal(response, await query.CountAsync(ct));
            var rows = await query.OrderBy(p => p.Name.ToLower()).ThenBy(p => p.Id).Skip(from).Take(size)
                .Select(p => new
                {
                    p.Id, p.Name, p.Origin, p.CreatedAt,
                    Owners = db.ProjectMembers.Where(m => m.ProjectId == p.Id && m.Role == ProjectRole.Owner)
                        .Join(db.Users, m => m.UserId, u => u.Id, (m, u) => new AdminProjectOwner(u.Id, u.DisplayName)).ToList(),
                    MemberCount = db.ProjectMembers.Count(m => m.ProjectId == p.Id),
                    IncidentCount = db.Incidents.Count(i => i.ProjectId == p.Id)
                }).ToListAsync(ct);
            return Results.Ok(rows.Select(r => new AdminProjectDto(r.Id, r.Name, r.Origin, r.Owners, r.MemberCount, r.IncidentCount, r.CreatedAt)));
        });

        group.MapPost("/{id:guid}/owners", async (Guid id, AddOwnerRequest request, ClaimsPrincipal principal, HauntOpsDbContext db,
            CancellationToken ct) =>
        {
            if (!await db.Projects.AnyAsync(p => p.Id == id, ct)) return Results.NotFound();
            var user = request.UserId is { } userId ? await db.Users.FirstOrDefaultAsync(u => u.Id == userId, ct) : null;
            if (user is null || user.IsDisabled)
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["userId"] = ["Choose an active user."] });

            var membership = await db.ProjectMembers.FirstOrDefaultAsync(m => m.ProjectId == id && m.UserId == user.Id, ct);
            var previous = membership?.Role;
            if (previous == ProjectRole.Owner) return Results.NoContent();
            if (membership is null) db.ProjectMembers.Add(new ProjectMember { ProjectId = id, UserId = user.Id, Role = ProjectRole.Owner });
            else membership.Role = ProjectRole.Owner;
            var details = new { user.Email, role = ProjectRole.Owner.ToString(), from = previous?.ToString() };
            Audit.Record(db, principal, id, "member.added_by_admin", "user", user.Id, details);
            Audit.Record(db, principal, null, "admin.project_owner_added", "project", id, details);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        }).RequireRateLimiting("actions");

        group.MapDelete("/{id:guid}", async (Guid id, ClaimsPrincipal principal, HauntOpsDbContext db, CancellationToken ct) =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var name = await db.Projects.Where(p => p.Id == id).Select(p => p.Name).FirstOrDefaultAsync(ct);
            if (name is null) return Results.NotFound();
            await db.Projects.Where(p => p.Id == id).ExecuteDeleteAsync(ct);
            Audit.Record(db, principal, id, "project.deleted_by_admin", "project", id, new { name });
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return Results.NoContent();
        }).RequireRateLimiting("actions");
    }

    private static string EscapeLike(string s) => s.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");
}
