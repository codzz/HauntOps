using System.Security.Claims;
using System.Text.Json;
using HauntOps.Api.Auth;
using HauntOps.Api.Lists;
using HauntOps.Domain;
using HauntOps.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace HauntOps.Api.Investigations;

public record HypothesisDto(
    Guid Id, Guid InvestigationId, int Rank, string Kind, string Explanation, decimal InvestigativeScore, string ScoreRationale,
    HypothesisStatus Status, JsonElement AffectedServices, JsonElement VerificationPlan, JsonElement Critique, JsonElement MissingEvidence,
    IReadOnlyList<Guid> SupportingEvidenceIds, IReadOnlyList<Guid> ContradictingEvidenceIds, DataOrigin Origin, FeedbackDto? Feedback);

public record FeedbackDto(string Verdict, string? Note, string? GivenBy, DateTimeOffset GivenAt);

public record FeedbackRequest(string? Verdict, string? Note);

/// <summary>
/// How often the investigator's ranking held up, from people's verdicts. Judged: investigations with at least one verdict.
/// TopHypothesisConfirmed: the first-ranked hypothesis was marked as the cause. ConfirmedInTopThree: one of the first three
/// was. NoneConfirmed: every judged hypothesis was rejected.
/// </summary>
public record AccuracyDto(int Judged, int TopHypothesisConfirmed, int ConfirmedInTopThree, int NoneConfirmed);

/// <summary>Ranked hypotheses of an investigation, written by the worker's analyst and critic stage.</summary>
public static class HypothesisEndpoints
{
    private const int MaxItems = 20;

    public static void MapHypothesisEndpoints(this WebApplication app)
    {
        app.MapGet("/api/v1/investigations/{id:guid}/hypotheses", async (Guid id, ClaimsPrincipal principal, HauntOpsDbContext db, HttpResponse response, CancellationToken ct) =>
        {
            var userId = principal.GetUserId();
            var visible = await db.Investigations.AnyAsync(i => i.Id == id && db.AccessibleProjects(userId).Any(p => p.Id == i.ProjectId), ct);
            if (!visible) return Results.NotFound();
            var query = db.Hypotheses.Where(h => h.InvestigationId == id && db.AccessibleProjects(userId).Any(p => p.Id == h.ProjectId));
            var hypotheses = await query.OrderBy(h => h.Rank).Take(MaxItems).ToListAsync(ct);
            ListQuery.SetTotal(response, hypotheses.Count < MaxItems ? hypotheses.Count : await query.CountAsync(ct));
            var ids = hypotheses.Select(h => h.Id).ToList();
            var links = await db.HypothesisEvidence.Where(l => ids.Contains(l.HypothesisId)).ToListAsync(ct);
            var feedback = await db.HypothesisFeedback.AsNoTracking().Where(f => ids.Contains(f.HypothesisId))
                .Select(f => new { f.HypothesisId, f.Verdict, f.Note, f.GivenAt, Name = db.Users.Where(u => u.Id == f.GivenBy).Select(u => u.DisplayName).FirstOrDefault() })
                .ToListAsync(ct);
            return Results.Ok(hypotheses.Select(h => new HypothesisDto(
                h.Id, h.InvestigationId, h.Rank, h.Kind, h.Explanation, h.InvestigativeScore, h.ScoreRationale, h.Status,
                Parse(h.AffectedServices), Parse(h.VerificationPlan), Parse(h.Critique), Parse(h.MissingEvidence),
                links.Where(l => l.HypothesisId == h.Id && l.Relation == EvidenceRelation.Supporting).Select(l => l.EvidenceId).ToList(),
                links.Where(l => l.HypothesisId == h.Id && l.Relation == EvidenceRelation.Contradicting).Select(l => l.EvidenceId).ToList(),
                h.Origin,
                feedback.Where(f => f.HypothesisId == h.Id).Select(f => new FeedbackDto(f.Verdict, f.Note, f.Name, f.GivenAt)).FirstOrDefault())));
        }).RequireAuthorization();

        // Any project member says whether a hypothesis was the cause. A null verdict clears it.
        app.MapPut("/api/v1/hypotheses/{id:guid}/feedback", async (Guid id, FeedbackRequest request, ClaimsPrincipal principal, HauntOpsDbContext db,
            CancellationToken ct) =>
        {
            var userId = principal.GetUserId();
            var hypothesis = await db.Hypotheses.AsNoTracking()
                .FirstOrDefaultAsync(h => h.Id == id && db.AccessibleProjects(userId).Any(p => p.Id == h.ProjectId), ct);
            if (hypothesis is null) return Results.NotFound();
            var verdict = request.Verdict?.Trim();
            if (verdict is not (null or "" or "Confirmed" or "Rejected"))
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["verdict"] = ["Verdict must be Confirmed, Rejected or empty."] });
            if (request.Note is { Length: > 2000 })
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["note"] = ["The note must be 2000 characters or fewer."] });

            var existing = await db.HypothesisFeedback.FirstOrDefaultAsync(f => f.HypothesisId == id, ct);
            if (string.IsNullOrEmpty(verdict))
            {
                if (existing is not null) db.HypothesisFeedback.Remove(existing);
            }
            else
            {
                var row = existing ?? new HypothesisFeedback { HypothesisId = id, ProjectId = hypothesis.ProjectId, InvestigationId = hypothesis.InvestigationId };
                row.Verdict = verdict;
                row.Note = string.IsNullOrWhiteSpace(request.Note) ? null : request.Note.Trim();
                row.GivenBy = userId;
                row.GivenAt = DateTimeOffset.UtcNow;
                if (existing is null) db.HypothesisFeedback.Add(row);
            }
            HauntOps.Api.Approvals.Audit.Record(db, principal, hypothesis.ProjectId, "hypothesis.feedback", "hypothesis", id,
                new { verdict = string.IsNullOrEmpty(verdict) ? null : verdict, rank = hypothesis.Rank, investigationId = hypothesis.InvestigationId });
            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException { SqlState: Npgsql.PostgresErrorCodes.UniqueViolation })
            {
                return Results.Problem("Someone gave a verdict on this hypothesis at the same time. Reload to see it.", statusCode: StatusCodes.Status409Conflict);
            }
            return Results.NoContent();
        }).RequireAuthorization().RequireRateLimiting("actions");

        // Accuracy across the projects the caller can see, or one of them.
        app.MapGet("/api/v1/insights/accuracy", async (Guid? projectId, ClaimsPrincipal principal, HauntOpsDbContext db, CancellationToken ct) =>
        {
            var userId = principal.GetUserId();
            // A project the caller cannot see is not found, as in search, rather than answering with zeros.
            if (projectId is { } asked && !await db.AccessibleProjects(userId).AnyAsync(p => p.Id == asked, ct)) return Results.NotFound();
            var judged = db.HypothesisFeedback.AsNoTracking().Where(f => db.AccessibleProjects(userId).Any(p => p.Id == f.ProjectId));
            if (projectId is { } pid) judged = judged.Where(f => f.ProjectId == pid);
            var rows = await judged.Join(db.Hypotheses, f => f.HypothesisId, h => h.Id, (f, h) => new { f.InvestigationId, f.Verdict, h.Rank }).ToListAsync(ct);
            var byInvestigation = rows.GroupBy(r => r.InvestigationId).ToList();
            return Results.Ok(new AccuracyDto(
                byInvestigation.Count,
                byInvestigation.Count(g => g.Any(r => r.Rank == 1 && r.Verdict == "Confirmed")),
                byInvestigation.Count(g => g.Any(r => r.Rank <= 3 && r.Verdict == "Confirmed")),
                byInvestigation.Count(g => g.All(r => r.Verdict == "Rejected"))));
        }).RequireAuthorization();
    }

    private static JsonElement Parse(string json) => JsonDocument.Parse(json).RootElement.Clone();
}
