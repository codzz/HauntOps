using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using HauntOps.Api.Auth;
using HauntOps.Api.Investigations;
using HauntOps.Api.Lists;
using HauntOps.Domain;
using HauntOps.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace HauntOps.Api.Approvals;

public record ProposeActionRequest(string? ActionType, string? Reason, string? IssueType);
/// <summary><c>Version</c> is the text the approver read; needed once the text has been edited.</summary>
public record DecideRequest(string? Note, int? Version = null);

public record ApprovalDto(
    Guid Id, Guid ProjectId, Guid IncidentId, string IncidentTitle, Guid? InvestigationId, string ActionType, string Destination,
    string Reason, string Risk, JsonElement Payload, ApprovalStatus Status, Guid? RequestedBy, DateTimeOffset RequestedAt,
    Guid? DecidedBy, DateTimeOffset? DecidedAt, string? DecisionNote, string? ExecutionResult, string? ExternalUrl,
    DateTimeOffset? ExecutedAt, DataOrigin Origin, int RequiredApprovals, IReadOnlyList<ApprovalVoteDto> Approvals, int EligibleApprovers,
    string? RequestedByName, string? ViewerBlocked,
    int Version, IReadOnlyList<ApprovalEditDto> Edits, JsonElement? OriginalPayload, bool ViewerCanEdit);

public record ApprovalEditDto(int Version, Guid UserId, string Name, DateTimeOffset At);

public record ApprovalVoteDto(Guid UserId, string Name, string? Note, DateTimeOffset At);

/// <summary>
/// Human-approved external actions. A project member proposes an action; the payload is built here from stored records
/// and stored, so what an owner approves is exactly what is sent. Editing the text while it waits makes a new version and
/// clears earlier approvals; an approval counts only for the version it names. Approving runs it once. Every step is audited.
/// </summary>
public static partial class ApprovalEndpoints
{
    private const int MaxPageSize = 100;

    /// <summary>
    /// Sort allow-list for <c>GET /api/v1/approvals</c>. Every order ends with requested time descending, then id, so
    /// paging is a partition when values tie. Status is stored as text, so it is ordered by enum rank (a SQL <c>CASE</c>).
    /// </summary>
    private static readonly IReadOnlyList<SortOption<Approval>> ApprovalSorts =
    [
        new("requestedAt", true, (q, desc) => q.OrderByDirection(a => a.RequestedAt, desc).ThenBy(a => a.Id)),
        // Undecided approvals stay last in both directions.
        new("decidedAt", true, (q, desc) => Tiebreak(q.OrderBy(a => a.DecidedAt == null).ThenByDirection(a => a.DecidedAt, desc))),
        new("status", false, (q, desc) => Tiebreak(q.OrderByDirection(a =>
            a.Status == ApprovalStatus.Pending ? 0
            : a.Status == ApprovalStatus.Approved ? 1
            : a.Status == ApprovalStatus.Rejected ? 2
            : a.Status == ApprovalStatus.Executed ? 3
            : a.Status == ApprovalStatus.ExecutionFailed ? 4
            : 5, desc)))
    ];

    /// <summary><c>GET /api/v1/incidents/{id}/approvals</c> has one fixed order and no <c>sort</c> parameter.</summary>
    private static readonly IReadOnlyList<SortOption<Approval>> IncidentApprovalSorts = [ApprovalSorts[0]];

    private static IOrderedQueryable<Approval> Tiebreak(IOrderedQueryable<Approval> query) =>
        query.ThenByDescending(a => a.RequestedAt).ThenBy(a => a.Id);

    public static void MapApprovalEndpoints(this WebApplication app)
    {
        MapEditEndpoint(app);
        app.MapPost("/api/v1/incidents/{id:guid}/approvals", async (Guid id, ProposeActionRequest request, ClaimsPrincipal principal,
            HauntOpsDbContext db, ActionExecutor executor, CancellationToken ct) =>
        {
            var userId = principal.GetUserId();
            var incident = await db.Incidents.FirstOrDefaultAsync(i => i.Id == id && db.AccessibleProjects(userId).Any(p => p.Id == i.ProjectId), ct);
            if (incident is null) return Results.NotFound();
            var errors = new Dictionary<string, string[]>();
            if (request.ActionType is null || !ActionExecutor.ActionTypes.Contains(request.ActionType))
                errors["actionType"] = [$"Action type must be one of: {string.Join(", ", ActionExecutor.ActionTypes)}."];
            if (request.Reason is { Length: > 1000 }) errors["reason"] = ["Reason must be 1000 characters or fewer."];
            var issueType = string.IsNullOrWhiteSpace(request.IssueType) ? "Task" : request.IssueType.Trim();
            if (!IssueTypePattern().IsMatch(issueType)) errors["issueType"] = ["Issue type must be 1 to 50 letters, digits or spaces."];
            if (errors.Count > 0) return Results.ValidationProblem(errors);
            if (await db.Approvals.AnyAsync(a => a.IncidentId == id && a.ActionType == request.ActionType && a.Status == ApprovalStatus.Pending, ct))
                return AlreadyWaiting();
            var twoApprovers = await db.Projects.AnyAsync(p => p.Id == incident.ProjectId && p.TwoApprovers, ct);
            if (twoApprovers && await ApproverRules.ActiveOwners(db, incident.ProjectId).CountAsync(o => o != userId, ct) < 2)
                return Results.Problem(ApproverRules.NotEnoughForProposal, statusCode: StatusCodes.Status409Conflict);

            var investigation = await db.Investigations.Where(v => v.IncidentId == id).OrderByDescending(v => v.CreatedAt).FirstOrDefaultAsync(ct);
            var report = investigation is null ? null
                : await db.IncidentReports.Where(r => r.InvestigationId == investigation.Id).OrderByDescending(r => r.CreatedAt).FirstOrDefaultAsync(ct);
            var integration = await db.Integrations.FirstOrDefaultAsync(i => i.ProjectId == incident.ProjectId && i.Kind == ActionExecutor.KindOf(request.ActionType!), ct);
            // A demo project holds demo fixture logs and repositories, so anything sent from it is labelled as demo data,
            // even for an incident a person typed in.
            var demo = incident.Origin == DataOrigin.Demo ||
                       await db.Projects.AnyAsync(p => p.Id == incident.ProjectId && p.Origin == DataOrigin.Demo, ct);
            var summaryText = Summary(incident, report, demo);
            var (destination, payload, risk) = request.ActionType == ActionExecutor.JiraIssue
                ? (integration is null ? "Jira (not configured)" : $"Jira project {Config(integration, "projectKey")} at {Config(integration, "siteUrl")}",
                   (object)new { issueType, summary = Truncate((demo ? "[DEMO DATA] " : "") + incident.Title, 250), description = summaryText },
                   "Creates one issue in Jira that people on that project can see. HauntOps cannot delete it afterwards.")
                : (integration is null ? "Slack (not configured)" : $"Slack {Config(integration, "channelLabel") ?? "channel of the stored webhook"}",
                   new { text = Truncate(summaryText, 3000) },
                   "Posts one message to the Slack channel. HauntOps cannot delete it afterwards.");

            var now = DateTimeOffset.UtcNow;
            var approval = new Approval
            {
                Id = Guid.NewGuid(), ProjectId = incident.ProjectId, IncidentId = incident.Id, InvestigationId = investigation?.Id,
                ActionType = request.ActionType!, Destination = destination,
                DestinationFingerprint = executor.Destination(integration),
                Reason = string.IsNullOrWhiteSpace(request.Reason) ? "No reason given." : request.Reason.Trim(), Risk = risk,
                Payload = JsonSerializer.Serialize(payload), Status = ApprovalStatus.Pending, RequestedBy = userId, RequestedAt = now,
                RequiredApprovals = twoApprovers ? 2 : 1,
                Origin = demo ? DataOrigin.Demo : DataOrigin.Live
            };
            db.Approvals.Add(approval);
            AddEvent(db, approval, "approval.requested", new { approvalId = approval.Id, actionType = approval.ActionType, destination }, now);
            Audit.Record(db, principal, approval.ProjectId, "approval.requested", "approval", approval.Id,
                new { approval.ActionType, approval.IncidentId, destination });
            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
            {
                return AlreadyWaiting(); // another request proposed the same action after the check above
            }
            return Results.Created($"/api/v1/approvals/{approval.Id}", await DtoAsync(db, approval, userId, ct));
        }).RequireAuthorization().RequireRateLimiting("actions");

        app.MapGet("/api/v1/incidents/{id:guid}/approvals", async (Guid id, int? skip, int? take, ClaimsPrincipal principal,
            HttpResponse response, HauntOpsDbContext db, CancellationToken ct) =>
        {
            var userId = principal.GetUserId();
            // Access first, so another project's incident ids cannot be probed through validation answers.
            if (!await db.Incidents.AnyAsync(i => i.Id == id && db.AccessibleProjects(userId).Any(p => p.Id == i.ProjectId), ct)) return Results.NotFound();
            if (!ListQuery.TryParse(skip, take, null, null, defaultTake: 50, maxTake: MaxPageSize, IncidentApprovalSorts, IncidentApprovalSorts[0],
                    out var list, out var problem))
                return problem!;
            var query = db.Approvals.Where(a => a.IncidentId == id);
            ListQuery.SetTotal(response, await query.CountAsync(ct));
            var rows = await list.Sort.Order(query, list.Descending).Skip(list.Skip).Take(list.Take ?? MaxPageSize).ToListAsync(ct);
            return Results.Ok(await DtosAsync(db, rows, userId, ct));
        }).RequireAuthorization();

        app.MapGet("/api/v1/approvals", async (ApprovalStatus? status, bool? decided, int? skip, int? take, string? sort, string? dir,
            ClaimsPrincipal principal, HttpResponse response, HauntOpsDbContext db, CancellationToken ct) =>
        {
            if (!ListQuery.TryParse(skip, take, sort, dir, defaultTake: MaxPageSize, maxTake: MaxPageSize, ApprovalSorts, ApprovalSorts[0],
                    out var list, out var problem))
                return problem!;
            var userId = principal.GetUserId();
            var query = db.Approvals.Where(a => db.AccessibleProjects(userId).Any(p => p.Id == a.ProjectId));
            if (status is not null) query = query.Where(a => a.Status == status);
            if (decided == true) query = query.Where(a => a.Status != ApprovalStatus.Pending);
            else if (decided == false) query = query.Where(a => a.Status == ApprovalStatus.Pending);
            ListQuery.SetTotal(response, await query.CountAsync(ct));
            var rows = await list.Sort.Order(query, list.Descending).Skip(list.Skip).Take(list.Take ?? MaxPageSize).ToListAsync(ct);
            return Results.Ok(await DtosAsync(db, rows, userId, ct));
        }).RequireAuthorization();

        app.MapPost("/api/v1/approvals/{id:guid}/approve", async (Guid id, DecideRequest? request, ClaimsPrincipal principal,
            HauntOpsDbContext db, ActionExecutor executor, CancellationToken ct) =>
        {
            var (approval, denied) = await ForOwnerAsync(db, principal, id, ct);
            if (approval is null) return denied!;
            if (request?.Note is { Length: > 1000 })
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["note"] = ["Note must be 1000 characters or fewer."] });
            var userId = principal.GetUserId();
            var now = DateTimeOffset.UtcNow;
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            // Approvals and edits run one after the other: an action never runs twice, two people approving at once are
            // both counted, and nobody approves text that was swapped meanwhile.
            var needsTwo = await LockAsync(db, approval, ct);
            if (approval.Status != ApprovalStatus.Pending) return Results.Problem("This approval was already decided.", statusCode: StatusCodes.Status409Conflict);
            // Without a version, only text that was never edited can be approved.
            if ((request?.Version ?? 1) != approval.Version) return Results.Problem(ApproverRules.TextChanged, statusCode: StatusCodes.Status409Conflict);
            var required = needsTwo ? 2 : approval.RequiredApprovals;
            if (required > 1)
            {
                if (approval.RequestedBy == userId)
                    return Results.Problem("You proposed this action, so two other owners must approve it.", statusCode: StatusCodes.Status403Forbidden);
                if ((await ApproverRules.AuthorsAsync(db, approval, ct)).Contains(userId))
                    return Results.Problem("You changed the text of this action, so two other owners must approve it.", statusCode: StatusCodes.Status403Forbidden);
                if (await db.ApprovalVotes.AnyAsync(v => v.ApprovalId == id && v.UserId == userId, ct))
                    return Results.Problem("You already approved this action. Another owner must approve it too.", statusCode: StatusCodes.Status409Conflict);
            }
            // An approval stops counting when its person is no longer an active owner.
            var approvedBefore = await db.ApprovalVotes.CountAsync(v => v.ApprovalId == id && ApproverRules.ActiveOwners(db, approval.ProjectId).Contains(v.UserId), ct);
            db.ApprovalVotes.Add(new ApprovalVote { ApprovalId = id, UserId = userId, Note = request?.Note, CreatedAt = now });
            approval.RequiredApprovals = required;
            if (approvedBefore + 1 < required)
            {
                AddEvent(db, approval, "approval.first_approved", new { approvalId = approval.Id, actionType = approval.ActionType }, now);
                Audit.Record(db, principal, approval.ProjectId, "approval.first_approved", "approval", approval.Id, new { note = request?.Note, approval.Version });
                await db.SaveChangesAsync(ct);
                await tx.CommitAsync(ct);
                return Results.Ok(await DtoAsync(db, approval, userId, ct));
            }
            approval.Status = ApprovalStatus.Approved;
            approval.DecidedBy = userId;
            approval.DecidedAt = now;
            approval.DecisionNote = request?.Note;
            AddEvent(db, approval, "approval.approved", new { approvalId = approval.Id, actionType = approval.ActionType }, now);
            Audit.Record(db, principal, approval.ProjectId, "approval.approved", "approval", approval.Id, new { note = request?.Note, approval.Version });
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct); // before sending, so a crash while sending cannot lead to a second send
            return Results.Ok(await ExecuteAndRecordAsync(db, executor, principal, approval, ct));
        }).RequireAuthorization().RequireRateLimiting("actions");

        // An approved action that failed (the provider was down, a token expired) or was not executed (no integration then)
        // runs again with exactly the same payload, after an owner asks for it. The original approval stands.
        app.MapPost("/api/v1/approvals/{id:guid}/retry", async (Guid id, ClaimsPrincipal principal, HauntOpsDbContext db, ActionExecutor executor,
            CancellationToken ct) =>
        {
            var (approval, denied) = await ForOwnerAsync(db, principal, id, ct);
            if (approval is null) return denied!;
            // Otherwise an action that one person approved earlier would get around the rule.
            if (await db.Projects.AnyAsync(p => p.Id == approval.ProjectId && p.TwoApprovers, ct)
                && await db.ApprovalVotes.CountAsync(v => v.ApprovalId == id, ct) < 2)
                return Results.Problem("One person approved this action before the project needed two approvers. Propose it again.", statusCode: StatusCodes.Status409Conflict);
            var claimed = await db.Approvals
                .Where(a => a.Id == id && (a.Status == ApprovalStatus.ExecutionFailed || a.Status == ApprovalStatus.NotExecuted))
                .ExecuteUpdateAsync(s => s.SetProperty(a => a.Status, ApprovalStatus.Approved), ct);
            if (claimed == 0)
                return Results.Problem("Only an action that failed or was not executed can be tried again.", statusCode: StatusCodes.Status409Conflict);
            await db.Entry(approval).ReloadAsync(ct);
            Audit.Record(db, principal, approval.ProjectId, "action.retried", "approval", approval.Id, new { approval.ActionType });
            await db.SaveChangesAsync(ct);
            return Results.Ok(await ExecuteAndRecordAsync(db, executor, principal, approval, ct));
        }).RequireAuthorization().RequireRateLimiting("actions");

        app.MapPost("/api/v1/approvals/{id:guid}/reject", async (Guid id, DecideRequest? request, ClaimsPrincipal principal,
            HauntOpsDbContext db, CancellationToken ct) =>
        {
            var (approval, denied) = await ForOwnerAsync(db, principal, id, ct);
            if (approval is null) return denied!;
            var note = request?.Note?.Trim();
            if (string.IsNullOrEmpty(note) || note.Length > 1000)
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["note"] = ["A reason for rejecting is required (at most 1000 characters)."] });
            var now = DateTimeOffset.UtcNow;
            var claimed = await db.Approvals.Where(a => a.Id == id && a.Status == ApprovalStatus.Pending).ExecuteUpdateAsync(s => s
                .SetProperty(a => a.Status, ApprovalStatus.Rejected).SetProperty(a => a.DecidedBy, principal.GetUserId())
                .SetProperty(a => a.DecidedAt, now).SetProperty(a => a.DecisionNote, note), ct);
            if (claimed == 0) return Results.Problem("This approval was already decided.", statusCode: StatusCodes.Status409Conflict);
            await db.Entry(approval).ReloadAsync(ct);
            AddEvent(db, approval, "approval.rejected", new { approvalId = approval.Id, actionType = approval.ActionType, note }, now);
            Audit.Record(db, principal, approval.ProjectId, "approval.rejected", "approval", approval.Id, new { note });
            await db.SaveChangesAsync(ct);
            return Results.Ok(await DtoAsync(db, approval, principal.GetUserId(), ct));
        }).RequireAuthorization().RequireRateLimiting("actions");
    }

    private static IResult AlreadyWaiting() =>
        Results.Problem("This action is already waiting for approval for this incident.", statusCode: StatusCodes.Status409Conflict);

    /// <summary>Runs an approved action once and records the outcome (event and audit entry), even if the client went away.</summary>
    private static async Task<ApprovalDto> ExecuteAndRecordAsync(HauntOpsDbContext db, ActionExecutor executor, ClaimsPrincipal principal,
        Approval approval, CancellationToken ct)
    {
        var outcome = await executor.ExecuteAsync(approval, ct);
        approval.Status = outcome.Status;
        approval.ExecutionResult = outcome.Result;
        approval.ExternalUrl = outcome.ExternalUrl;
        approval.ExecutedAt = DateTimeOffset.UtcNow;
        var action = outcome.Status switch
        {
            ApprovalStatus.Executed => "action.executed",
            ApprovalStatus.NotExecuted => "action.not_executed",
            _ => "action.failed"
        };
        AddEvent(db, approval, action, new { approvalId = approval.Id, actionType = approval.ActionType, result = outcome.Result, externalUrl = outcome.ExternalUrl }, approval.ExecutedAt.Value);
        Audit.Record(db, principal, approval.ProjectId, action, "approval", approval.Id,
            new { approval.ActionType, approval.Destination, result = outcome.Result, externalUrl = outcome.ExternalUrl });
        await db.SaveChangesAsync(CancellationToken.None);
        return await DtoAsync(db, approval, principal.GetUserId(), ct);
    }

    /// <summary>
    /// Locks the project row, so the setting cannot change meanwhile, then the action, and reloads it. Returns whether the
    /// project needs two approvers. Always in this order, so two requests cannot wait for each other.
    /// </summary>
    private static async Task<bool> LockAsync(HauntOpsDbContext db, Approval approval, CancellationToken ct)
    {
        var needsTwo = await db.Projects.FromSql($"SELECT * FROM projects WHERE id = {approval.ProjectId} FOR SHARE").Select(p => p.TwoApprovers).SingleAsync(ct);
        await db.Approvals.FromSql($"SELECT * FROM approvals WHERE id = {approval.Id} FOR UPDATE").Select(a => a.Id).ToListAsync(ct);
        await db.Entry(approval).ReloadAsync(ct);
        return needsTwo;
    }

    private static async Task<(Approval? Approval, IResult? Denied)> ForOwnerAsync(HauntOpsDbContext db, ClaimsPrincipal principal, Guid id, CancellationToken ct)
    {
        var userId = principal.GetUserId();
        var approval = await db.Approvals.FirstOrDefaultAsync(a => a.Id == id && db.AccessibleProjects(userId).Any(p => p.Id == a.ProjectId), ct);
        if (approval is null) return (null, Results.NotFound());
        var isOwner = await db.ProjectMembers.AnyAsync(m => m.ProjectId == approval.ProjectId && m.UserId == userId && m.Role == ProjectRole.Owner, ct);
        return isOwner ? (approval, null) : (null, Results.Problem("Only project owners can approve or reject actions.", statusCode: StatusCodes.Status403Forbidden));
    }

    private static void AddEvent(HauntOpsDbContext db, Approval approval, string type, object payload, DateTimeOffset at)
    {
        var evt = new IncidentEvent
        {
            Id = Guid.NewGuid(), ProjectId = approval.ProjectId, IncidentId = approval.IncidentId, InvestigationId = approval.InvestigationId,
            Type = type, Origin = approval.Origin, CreatedAt = at, Payload = JsonSerializer.Serialize(payload)
        };
        db.IncidentEvents.Add(evt);
        db.OutboxMessages.Add(OutboxMessages.ForEvent(evt, at));
    }

    /// <summary>The text sent to Jira or Slack: the incident and, when there is one, the report's headline and gaps.</summary>
    private static string Summary(Incident incident, IncidentReport? report, bool demo)
    {
        var text = new StringBuilder();
        if (demo) text.Append("[DEMO DATA] This incident is from the HauntOps demo profile, not a live system.\n\n");
        text.Append($"Incident: {incident.Title} (severity {incident.Severity}, status {incident.Status}).");
        if (incident.OccurredAt is { } at) text.Append($" Started {at:u}.");
        text.Append("\n\n");
        if (report is null)
        {
            text.Append("No HauntOps report exists for this incident yet.");
            return Truncate(text.ToString(), 8000);
        }
        using var content = JsonDocument.Parse(report.Content);
        var root = content.RootElement;
        if (root.TryGetProperty("headline", out var headline)) text.Append(headline.GetString()).Append("\n\n");
        text.Append("The investigative score ranks hypotheses by evidence; it is not a probability.");
        if (root.TryGetProperty("unknowns", out var unknowns) && unknowns.GetArrayLength() > 0)
            text.Append("\n\nStill unknown: ").Append(string.Join("; ", unknowns.EnumerateArray().Take(3).Select(u => u.GetString())));
        if (root.TryGetProperty("nextSteps", out var steps) && steps.GetArrayLength() > 0)
            text.Append("\n\nNext steps: ").Append(string.Join("; ", steps.EnumerateArray().Take(3).Select(s => s.GetString())));
        text.Append($"\n\nHauntOps incident id: {incident.Id}");
        return Truncate(text.ToString(), 8000);
    }

    private static string? Config(Integration i, string name)
    {
        using var doc = JsonDocument.Parse(i.Config);
        return doc.RootElement.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    }

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..(max - 1)] + "…";

    private static async Task<ApprovalDto> DtoAsync(HauntOpsDbContext db, Approval a, Guid viewerId, CancellationToken ct) => (await DtosAsync(db, [a], viewerId, ct))[0];

    private static async Task<List<ApprovalDto>> DtosAsync(HauntOpsDbContext db, List<Approval> rows, Guid viewerId, CancellationToken ct)
    {
        var ids = rows.Select(r => r.Id).ToList();
        var projectIds = rows.Select(r => r.ProjectId).Distinct().ToList();
        var votes = (await db.ApprovalVotes.Where(v => ids.Contains(v.ApprovalId)).OrderBy(v => v.CreatedAt).ToListAsync(ct)).ToLookup(v => v.ApprovalId);
        var needTwo = (await db.Projects.Where(p => projectIds.Contains(p.Id) && p.TwoApprovers).Select(p => p.Id).ToListAsync(ct)).ToHashSet();
        var owners = (await db.ProjectMembers.Where(m => projectIds.Contains(m.ProjectId) && m.Role == ProjectRole.Owner
                && db.Users.Any(u => u.Id == m.UserId && !u.IsDisabled)).Select(m => new { m.ProjectId, m.UserId }).ToListAsync(ct))
            .ToLookup(m => m.ProjectId, m => m.UserId);
        var edits = (await db.ApprovalEdits.Where(e => ids.Contains(e.ApprovalId)).OrderBy(e => e.Version).ToListAsync(ct)).ToLookup(e => e.ApprovalId);
        var people = votes.SelectMany(g => g.Select(v => v.UserId)).Concat(edits.SelectMany(g => g.Select(e => e.UserId))).Concat(rows.Where(r => r.RequestedBy != null).Select(r => r.RequestedBy!.Value)).Distinct().ToList();
        var names = await db.Users.Where(u => people.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.DisplayName, ct);
        var incidentIds = rows.Select(r => r.IncidentId).Distinct().ToList();
        var titles = await db.Incidents.Where(i => incidentIds.Contains(i.Id)).ToDictionaryAsync(i => i.Id, i => i.Title, ct);
        return rows.Select(a =>
        {
            var pending = a.Status == ApprovalStatus.Pending;
            var required = pending && needTwo.Contains(a.ProjectId) ? 2 : a.RequiredApprovals;
            // While it waits, only approvals that still count are shown; afterwards, everyone who approved.
            var approvals = votes[a.Id].Where(v => !pending || owners[a.ProjectId].Contains(v.UserId))
                .Select(v => new ApprovalVoteDto(v.UserId, names.GetValueOrDefault(v.UserId, ""), v.Note, v.CreatedAt)).ToList();
            var blocked = !pending || required < 2 ? null
                : a.RequestedBy == viewerId ? "proposer"
                : edits[a.Id].Any(e => e.UserId == viewerId) ? "editor"
                : approvals.Any(v => v.UserId == viewerId) ? "approved" : null;
            return new ApprovalDto(
                a.Id, a.ProjectId, a.IncidentId, titles.GetValueOrDefault(a.IncidentId, ""), a.InvestigationId, a.ActionType, a.Destination,
            a.Reason, a.Risk, JsonDocument.Parse(a.Payload).RootElement.Clone(), a.Status, a.RequestedBy, a.RequestedAt, a.DecidedBy,
            a.DecidedAt, a.DecisionNote, a.ExecutionResult, a.ExternalUrl, a.ExecutedAt, a.Origin,
            required, approvals, owners[a.ProjectId].Count(o => required < 2 || (o != a.RequestedBy && edits[a.Id].All(e => e.UserId != o))),
            a.RequestedBy is { } by ? names.GetValueOrDefault(by) : null, blocked,
            a.Version, edits[a.Id].Select(e => new ApprovalEditDto(e.Version, e.UserId, names.GetValueOrDefault(e.UserId, ""), e.CreatedAt)).ToList(),
            edits[a.Id].FirstOrDefault() is { } first ? JsonDocument.Parse(first.PreviousPayload).RootElement.Clone() : null,
            pending && (a.RequestedBy == viewerId || owners[a.ProjectId].Contains(viewerId)));
        }).ToList();
    }

    [GeneratedRegex("^[A-Za-z0-9 ]{1,50}$")]
    private static partial Regex IssueTypePattern();
}
