using System.Security.Claims;
using System.Text.Json;
using HauntOps.Api.Approvals;
using HauntOps.Api.Auth;
using HauntOps.Api.Investigations;
using HauntOps.Api.Realtime;
using HauntOps.Domain;
using HauntOps.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace HauntOps.Api.Projects;

public record AddMemberRequest(string? Email, ProjectRole? Role);
public record ChangeRoleRequest(ProjectRole? Role);
public record MemberDto(Guid UserId, string Email, string DisplayName, ProjectRole Role, DataOrigin Origin);

/// <summary>Project sharing. Any member can list members; only owners add or remove them. A project always keeps an owner.</summary>
public static class MemberEndpoints
{
    public static void MapMemberEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/v1/projects/{id:guid}/members").RequireAuthorization();

        group.MapGet("/", async (Guid id, ClaimsPrincipal principal, HauntOpsDbContext db, CancellationToken ct) =>
        {
            if (await RoleOf(db, id, principal.GetUserId(), ct) is null) return Results.NotFound();
            // Order before projecting: EF cannot translate ordering on a projected record.
            var rows = await db.ProjectMembers
                .Where(m => m.ProjectId == id)
                .Join(db.Users, m => m.UserId, u => u.Id, (m, u) => new { User = u, m.Role })
                .OrderBy(r => r.User.Email)
                .ToListAsync(ct);
            return Results.Ok(rows.Select(r => new MemberDto(r.User.Id, r.User.Email, r.User.DisplayName, r.Role, r.User.Origin)));
        });

        group.MapPost("/", async (Guid id, AddMemberRequest request, ClaimsPrincipal principal, HauntOpsDbContext db, CancellationToken ct) =>
        {
            var role = await RoleOf(db, id, principal.GetUserId(), ct);
            if (role is null) return Results.NotFound();
            if (role != ProjectRole.Owner) return Results.Problem("Only project owners can add members.", statusCode: StatusCodes.Status403Forbidden);

            var email = AccountRules.NormalizeEmail(request.Email);
            if (email is null) return Results.ValidationProblem(new Dictionary<string, string[]> { ["email"] = ["A valid email address is required."] });
            var newRole = request.Role ?? ProjectRole.Member;
            if (!Enum.IsDefined(newRole)) return Results.ValidationProblem(new Dictionary<string, string[]> { ["role"] = ["Role must be Owner or Member."] });

            // Users are created by an administrator; owners can only share with existing accounts.
            var user = await db.Users.FirstOrDefaultAsync(u => u.Email == email, ct);
            if (user is null) return Results.Problem("No HauntOps user has this email. Ask an administrator to create the account first.", statusCode: StatusCodes.Status404NotFound);
            if (await db.ProjectMembers.AnyAsync(m => m.ProjectId == id && m.UserId == user.Id, ct))
                return Results.Problem("This user is already a member of the project.", statusCode: StatusCodes.Status409Conflict);

            db.ProjectMembers.Add(new ProjectMember { ProjectId = id, UserId = user.Id, Role = newRole });
            Audit.Record(db, principal, id, "member.added", "user", user.Id, new { user.Email, role = newRole.ToString() });
            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException { SqlState: Npgsql.PostgresErrorCodes.UniqueViolation })
            {
                return Results.Problem("This user is already a member of the project.", statusCode: StatusCodes.Status409Conflict);
            }
            return Results.Created($"/api/v1/projects/{id}/members/{user.Id}", new MemberDto(user.Id, user.Email, user.DisplayName, newRole, user.Origin));
        });

        group.MapDelete("/{userId:guid}", async (Guid id, Guid userId, ClaimsPrincipal principal, HauntOpsDbContext db,
            ConnectionRegistry connections, CancellationToken ct) =>
        {
            var callerId = principal.GetUserId();
            var role = await RoleOf(db, id, callerId, ct);
            if (role is null) return Results.NotFound();
            // Owners remove anyone; members may only leave.
            if (role != ProjectRole.Owner && userId != callerId)
                return Results.Problem("Only project owners can remove other members.", statusCode: StatusCodes.Status403Forbidden);

            await using var tx = await db.Database.BeginTransactionAsync(ct);
            // Lock the project's owner rows so two owners removing each other at once cannot leave the project ownerless.
            var owners = await db.ProjectMembers
                .FromSql($"SELECT * FROM project_members WHERE project_id = {id} AND role = 'Owner' FOR UPDATE")
                .Select(m => m.UserId)
                .ToListAsync(ct);
            var member = await db.ProjectMembers.FirstOrDefaultAsync(m => m.ProjectId == id && m.UserId == userId, ct);
            if (member is null) return Results.NotFound();
            if (member.Role == ProjectRole.Owner && owners.Count <= 1)
                return Results.Problem("A project must keep at least one owner. Add another owner first.", statusCode: StatusCodes.Status409Conflict);
            if (member.Role == ProjectRole.Owner && await ApproverRules.WouldLeaveTooFewAsync(db, id, userId, ct))
                return Results.Problem(ApproverRules.OwnerNeeded, statusCode: StatusCodes.Status409Conflict);

            db.ProjectMembers.Remove(member);
            var unassigned = await UnassignAsync(db, id, userId, callerId, ct);
            await TurnOffAutoInvestigateOfAsync(db, principal, id, userId, ct);
            Audit.Record(db, principal, id, userId == callerId ? "member.left" : "member.removed", "user", userId,
                new { role = member.Role.ToString(), unassignedIncidents = unassigned });
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            // Live updates for this project's investigations stop on the removed user's open connections.
            await connections.RevokeProjectAsync(userId, id);
            return Results.NoContent();
        });

        // Owners promote a member to owner or make an owner a member; the project always keeps one owner.
        group.MapPatch("/{userId:guid}", async (Guid id, Guid userId, ChangeRoleRequest request, ClaimsPrincipal principal, HauntOpsDbContext db,
            CancellationToken ct) =>
        {
            var role = await RoleOf(db, id, principal.GetUserId(), ct);
            if (role is null) return Results.NotFound();
            if (role != ProjectRole.Owner) return Results.Problem("Only project owners can change roles.", statusCode: StatusCodes.Status403Forbidden);
            if (request.Role is not { } newRole || !Enum.IsDefined(newRole))
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["role"] = ["Role must be Owner or Member."] });

            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var owners = await db.ProjectMembers
                .FromSql($"SELECT * FROM project_members WHERE project_id = {id} AND role = 'Owner' FOR UPDATE")
                .Select(m => m.UserId)
                .ToListAsync(ct);
            var member = await db.ProjectMembers.FirstOrDefaultAsync(m => m.ProjectId == id && m.UserId == userId, ct);
            if (member is null) return Results.NotFound();
            if (member.Role == newRole) return Results.Ok(await DtoAsync(db, member, ct));
            if (member.Role == ProjectRole.Owner && owners.Count <= 1)
                return Results.Problem("A project must keep at least one owner. Make someone else an owner first.", statusCode: StatusCodes.Status409Conflict);
            if (member.Role == ProjectRole.Owner && await ApproverRules.WouldLeaveTooFewAsync(db, id, userId, ct))
                return Results.Problem(ApproverRules.OwnerNeeded, statusCode: StatusCodes.Status409Conflict);
            var previous = member.Role;
            member.Role = newRole;
            Audit.Record(db, principal, id, "member.role_changed", "user", userId, new { from = previous.ToString(), to = newRole.ToString() });
            if (newRole != ProjectRole.Owner) await TurnOffAutoInvestigateOfAsync(db, principal, id, userId, ct);
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return Results.Ok(await DtoAsync(db, member, ct));
        }).RequireRateLimiting("actions");
    }

    private static async Task<MemberDto> DtoAsync(HauntOpsDbContext db, ProjectMember m, CancellationToken ct)
    {
        var u = await db.Users.AsNoTracking().SingleAsync(x => x.Id == m.UserId, ct);
        return new MemberDto(u.Id, u.Email, u.DisplayName, m.Role, u.Origin);
    }

    private static Task<ProjectRole?> RoleOf(HauntOpsDbContext db, Guid projectId, Guid userId, CancellationToken ct) =>
        db.ProjectMembers.Where(m => m.ProjectId == projectId && m.UserId == userId).Select(m => (ProjectRole?)m.Role).FirstOrDefaultAsync(ct);

    /// <summary>
    /// A person who leaves a project stops being the assignee of its incidents, and each incident's history says so. Saved
    /// with the caller's changes. Returns how many incidents were unassigned.
    /// </summary>
    /// <summary>
    /// Auto-investigate runs in the name of the owner who turned it on. When that person leaves or stops being an owner,
    /// it is switched off (and audited) instead of staying on in the settings while nothing runs.
    /// </summary>
    private static async Task TurnOffAutoInvestigateOfAsync(HauntOpsDbContext db, ClaimsPrincipal principal, Guid projectId, Guid userId, CancellationToken ct)
    {
        var project = await db.Projects.FirstOrDefaultAsync(p => p.Id == projectId && p.AutoInvestigate && p.AutoInvestigateBy == userId, ct);
        if (project is null) return;
        project.AutoInvestigate = false;
        project.AutoInvestigateSince = null;
        project.AutoInvestigateBy = null;
        Audit.Record(db, principal, projectId, "project.updated", "project", projectId, new { autoInvestigate = false, reason = "owner_no_longer_owner" });
    }

    private static async Task<int> UnassignAsync(HauntOpsDbContext db, Guid projectId, Guid userId, Guid removedBy, CancellationToken ct)
    {
        var incidents = await db.Incidents.Where(i => i.ProjectId == projectId && i.AssigneeId == userId).ToListAsync(ct);
        var now = DateTimeOffset.UtcNow;
        foreach (var incident in incidents)
        {
            incident.AssigneeId = null;
            var evt = new IncidentEvent
            {
                Id = Guid.NewGuid(), ProjectId = projectId, IncidentId = incident.Id, InvestigationId = null,
                Type = "incident.assigned", Origin = DataOrigin.Live, CreatedAt = now,
                Payload = JsonSerializer.Serialize(new { assignedBy = removedBy, assignedTo = (Guid?)null, assignedToName = (string?)null, reason = "member_removed" })
            };
            db.IncidentEvents.Add(evt);
            db.OutboxMessages.Add(OutboxMessages.ForEvent(evt, now));
        }
        return incidents.Count;
    }
}
