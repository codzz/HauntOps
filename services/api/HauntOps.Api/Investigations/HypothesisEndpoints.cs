using System.Security.Claims;
using System.Text.Json;
using HauntOps.Api.Auth;
using HauntOps.Domain;
using HauntOps.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace HauntOps.Api.Investigations;

public record HypothesisDto(
    Guid Id, Guid InvestigationId, int Rank, string Kind, string Explanation, decimal InvestigativeScore, string ScoreRationale,
    HypothesisStatus Status, JsonElement AffectedServices, JsonElement VerificationPlan, JsonElement Critique, JsonElement MissingEvidence,
    IReadOnlyList<Guid> SupportingEvidenceIds, IReadOnlyList<Guid> ContradictingEvidenceIds, DataOrigin Origin);

/// <summary>Ranked hypotheses of an investigation, written by the worker's analyst and critic stage.</summary>
public static class HypothesisEndpoints
{
    public static void MapHypothesisEndpoints(this WebApplication app)
    {
        app.MapGet("/api/v1/investigations/{id:guid}/hypotheses", async (Guid id, ClaimsPrincipal principal, HauntOpsDbContext db, CancellationToken ct) =>
        {
            var userId = principal.GetUserId();
            var visible = await db.Investigations.AnyAsync(i => i.Id == id && db.AccessibleProjects(userId).Any(p => p.Id == i.ProjectId), ct);
            if (!visible) return Results.NotFound();
            var hypotheses = await db.Hypotheses
                .Where(h => h.InvestigationId == id && db.AccessibleProjects(userId).Any(p => p.Id == h.ProjectId))
                .OrderBy(h => h.Rank).Take(20).ToListAsync(ct);
            var ids = hypotheses.Select(h => h.Id).ToList();
            var links = await db.HypothesisEvidence.Where(l => ids.Contains(l.HypothesisId)).ToListAsync(ct);
            return Results.Ok(hypotheses.Select(h => new HypothesisDto(
                h.Id, h.InvestigationId, h.Rank, h.Kind, h.Explanation, h.InvestigativeScore, h.ScoreRationale, h.Status,
                Parse(h.AffectedServices), Parse(h.VerificationPlan), Parse(h.Critique), Parse(h.MissingEvidence),
                links.Where(l => l.HypothesisId == h.Id && l.Relation == EvidenceRelation.Supporting).Select(l => l.EvidenceId).ToList(),
                links.Where(l => l.HypothesisId == h.Id && l.Relation == EvidenceRelation.Contradicting).Select(l => l.EvidenceId).ToList(),
                h.Origin)));
        }).RequireAuthorization();
    }

    private static JsonElement Parse(string json) => JsonDocument.Parse(json).RootElement.Clone();
}
