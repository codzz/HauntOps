using HauntOps.Domain;
using HauntOps.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace HauntOps.Api.Approvals;

/// <summary>
/// Who may approve outside actions when a project needs two approvers: owners whose account is active, never the person
/// who proposed the action.
/// </summary>
public static class ApproverRules
{
    public const int MinimumOwners = 2;
    public const string TooFewOwners = "Two approvers need at least two active owners. Make another member an owner first.";
    public const string OwnerNeeded = "This project needs two approvers for outside actions, so it must keep at least two active owners. Add another owner, or turn that setting off first.";
    public const string NotEnoughForProposal = "This project needs two owners to approve, and you cannot approve your own proposal, so too few owners are left. Ask a member who is not an owner to propose it, or add another owner.";

    /// <summary>User ids of the owners whose account is active.</summary>
    public static IQueryable<Guid> ActiveOwners(HauntOpsDbContext db, Guid projectId) =>
        db.ProjectMembers.Where(m => m.ProjectId == projectId && m.Role == ProjectRole.Owner && db.Users.Any(u => u.Id == m.UserId && !u.IsDisabled))
            .Select(m => m.UserId);

    /// <summary>Locks the project's owner rows, as removing or demoting an owner does, and counts the active ones.</summary>
    public static async Task<int> LockAndCountOwnersAsync(HauntOpsDbContext db, Guid projectId, CancellationToken ct)
    {
        await db.ProjectMembers.FromSql($"SELECT * FROM project_members WHERE project_id = {projectId} AND role = 'Owner' FOR UPDATE")
            .Select(m => m.UserId).ToListAsync(ct);
        return await ActiveOwners(db, projectId).CountAsync(ct);
    }

    /// <summary>True when the project needs two approvers and would have too few without this owner. Call it with the owner rows locked.</summary>
    public static async Task<bool> WouldLeaveTooFewAsync(HauntOpsDbContext db, Guid projectId, Guid ownerId, CancellationToken ct) =>
        await db.Projects.AnyAsync(p => p.Id == projectId && p.TwoApprovers, ct)
        && await ActiveOwners(db, projectId).CountAsync(id => id != ownerId, ct) < MinimumOwners;
}
