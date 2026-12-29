using System.Security.Claims;
using System.Text.Json;
using HauntOps.Api.Auth;
using HauntOps.Domain;
using HauntOps.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace HauntOps.Api.Approvals;

public static partial class ApprovalEndpoints
{
    /// <summary><c>PATCH /api/v1/approvals/{id}</c>: the proposer or an owner changes the text of an action that still waits.</summary>
    private static void MapEditEndpoint(WebApplication app) =>
        app.MapPatch("/api/v1/approvals/{id:guid}", async (Guid id, EditActionRequest request, ClaimsPrincipal principal,
            HauntOpsDbContext db, CancellationToken ct) =>
        {
            var userId = principal.GetUserId();
            var approval = await db.Approvals.FirstOrDefaultAsync(a => a.Id == id && db.AccessibleProjects(userId).Any(p => p.Id == a.ProjectId), ct);
            if (approval is null) return Results.NotFound();
            if (approval.RequestedBy != userId
                && !await db.ProjectMembers.AnyAsync(m => m.ProjectId == approval.ProjectId && m.UserId == userId && m.Role == ProjectRole.Owner, ct))
                return Results.Problem("Only the person who proposed this action and project owners can change its text.", statusCode: StatusCodes.Status403Forbidden);
            if (request.Version is null)
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["version"] = ["The version you started from is required."] });

            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var needsTwo = await LockAsync(db, approval, ct);
            if (approval.Status != ApprovalStatus.Pending)
                return Results.Problem("This action was already decided, so its text can no longer change.", statusCode: StatusCodes.Status409Conflict);
            var payload = ActionText.Edit(approval, request, out var errors);
            if (payload is null) return Results.ValidationProblem(errors);
            if (request.Version != approval.Version)
                return Results.Problem("Someone else changed the text after you opened it. Copy your text, then load the new version.", statusCode: StatusCodes.Status409Conflict);
            // Compared by field, because the database stores the JSON with its own spacing.
            var changed = ChangedFields(approval.Payload, payload);
            if (changed.Length == 0) return Results.Ok(await DtoAsync(db, approval, userId, ct));

            if (needsTwo || approval.RequiredApprovals > 1)
            {
                var authors = await ApproverRules.AuthorsAsync(db, approval, ct);
                // Someone who already wrote part of it takes no approver away by editing again.
                if (authors.Add(userId) && await ApproverRules.ActiveOwners(db, approval.ProjectId).CountAsync(o => !authors.Contains(o), ct) < ApproverRules.MinimumOwners)
                    return Results.Problem(ApproverRules.NotEnoughForEdit, statusCode: StatusCodes.Status409Conflict);
            }

            var now = DateTimeOffset.UtcNow;
            var cleared = await db.ApprovalVotes.Where(v => v.ApprovalId == id).ToListAsync(ct);
            db.ApprovalVotes.RemoveRange(cleared);
            approval.Version++;
            db.ApprovalEdits.Add(new ApprovalEdit { ApprovalId = id, Version = approval.Version, UserId = userId, PreviousPayload = approval.Payload, CreatedAt = now });
            approval.Payload = payload;
            var clearedApprovals = cleared.Select(v => v.UserId).ToArray();
            AddEvent(db, approval, "approval.edited", new { approvalId = id, actionType = approval.ActionType, version = approval.Version, clearedApprovals }, now);
            Audit.Record(db, principal, approval.ProjectId, "approval.edited", "approval", id, new { version = approval.Version, changed, clearedApprovals });
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return Results.Ok(await DtoAsync(db, approval, userId, ct));
        }).RequireAuthorization().RequireRateLimiting("actions");

    private static string[] ChangedFields(string before, string after)
    {
        using var a = JsonDocument.Parse(before);
        using var b = JsonDocument.Parse(after);
        return [.. b.RootElement.EnumerateObject().Where(p => p.Value.GetString() != a.RootElement.GetProperty(p.Name).GetString()).Select(p => p.Name)];
    }
}
