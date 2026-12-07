using System.Security.Claims;
using System.Text.Json;
using HauntOps.Api.Auth;
using HauntOps.Api.Lists;
using HauntOps.Contracts.EvidenceItemSchema;
using HauntOps.Domain;
using HauntOps.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace HauntOps.Api.Investigations;

public static class EvidenceEndpoints
{
    private const int MaxItems = 200;

    public static void MapEvidenceEndpoints(this WebApplication app)
    {
        app.MapGet("/api/v1/incidents/{id:guid}/evidence", async (
            Guid id, Guid? investigationId, ClaimsPrincipal principal, HauntOpsDbContext db, HttpResponse response, CancellationToken ct) =>
        {
            var userId = principal.GetUserId();
            var visible = await db.Incidents.AnyAsync(i => i.Id == id && db.AccessibleProjects(userId).Any(p => p.Id == i.ProjectId), ct);
            if (!visible) return Results.NotFound();

            // Evidence is filtered by incident and by the caller's projects, so ids from elsewhere return nothing.
            var query = db.Evidence.Where(e => e.IncidentId == id && db.AccessibleProjects(userId).Any(p => p.Id == e.ProjectId));
            if (investigationId is not null) query = query.Where(e => e.InvestigationId == investigationId);
            var rows = await query.OrderBy(e => e.CollectedAt).ThenBy(e => e.Id).Take(MaxItems).ToListAsync(ct);
            // The body stays capped; the header tells the client how many there are, so it can say the list is cut short.
            ListQuery.SetTotal(response, rows.Count < MaxItems ? rows.Count : await query.CountAsync(ct));
            // The collecting agent ranks its evidence (metadata.rank, most significant first). Evidence without a rank keeps time order.
            var ordered = rows
                .OrderBy(e => e.CollectedAt)
                .ThenBy(e => RankOf(e) ?? int.MaxValue)
                .ThenBy(e => e.OccurredAt)
                .ThenBy(e => e.Id);
            return Results.Ok(ordered.Select(ToItem));
        }).RequireAuthorization();
    }

    private static int? RankOf(Evidence e)
    {
        using var doc = JsonDocument.Parse(e.Metadata);
        return doc.RootElement.ValueKind == JsonValueKind.Object &&
               doc.RootElement.TryGetProperty("rank", out var rank) && rank.TryGetInt32(out var value)
            ? value
            : null;
    }

    public static EvidenceItem ToItem(Evidence e) => new()
    {
        SchemaVersion = 1,
        Id = e.Id,
        InvestigationId = e.InvestigationId,
        Type = e.Type switch
        {
            EvidenceType.Log => EvidenceItemType.Log,
            EvidenceType.Commit => EvidenceItemType.Commit,
            EvidenceType.SourceFile => EvidenceItemType.SourceFile,
            EvidenceType.Analyzer => EvidenceItemType.Analyzer,
            EvidenceType.Reproduction => EvidenceItemType.Reproduction,
            EvidenceType.Metric => EvidenceItemType.Metric,
            EvidenceType.Deployment => EvidenceItemType.Deployment,
            _ => EvidenceItemType.Other
        },
        Provider = e.Provider,
        SourceRef = e.SourceRef,
        Title = e.Title,
        Summary = e.Summary,
        OccurredAt = e.OccurredAt,
        CollectedAt = e.CollectedAt,
        Excerpt = e.Excerpt,
        Metadata = JsonDocument.Parse(e.Metadata).RootElement.Clone(),
        Reliability = (double)e.Reliability,
        ReliabilityNotes = e.ReliabilityNotes,
        Origin = e.Origin switch
        {
            DataOrigin.Demo => EvidenceItemOrigin.Demo,
            DataOrigin.Recorded => EvidenceItemOrigin.Recorded,
            _ => EvidenceItemOrigin.Live
        }
    };
}
