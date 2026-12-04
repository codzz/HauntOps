using System.Security.Claims;
using HauntOps.Api.Auth;
using HauntOps.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace HauntOps.Api.Search;

public record IncidentHit(
    Guid Id, Guid ProjectId, string ProjectName, string Title, string Status, string Severity, string Origin,
    DateTimeOffset? OccurredAt, DateTimeOffset CreatedAt, float Rank, string Snippet);

public record EvidenceHit(
    Guid Id, Guid ProjectId, Guid IncidentId, Guid InvestigationId, string IncidentTitle, string Type, string Title, string Origin,
    DateTimeOffset CollectedAt, float Rank, string Snippet);

public record SearchResponse(string Query, IReadOnlyList<IncidentHit> Incidents, IReadOnlyList<EvidenceHit> Evidence);

/// <summary>
/// PostgreSQL full-text search over incidents and evidence (generated tsvector columns, GIN indexes; see the
/// FullTextSearch migration). Results are limited to projects the caller can access.
/// </summary>
public static class SearchEndpoints
{
    // Marks matched terms in snippets. Uncommon characters, so log text is unlikely to contain them; snippets are
    // still untrusted text and the web app renders them as text.
    public const string MarkStart = "\u27E6";
    public const string MarkEnd = "\u27E7";
    private const int MaxTake = 50;

    public static void MapSearchEndpoints(this WebApplication app)
    {
        app.MapGet("/api/v1/search", async (string? q, Guid? projectId, int? take, ClaimsPrincipal principal, HauntOpsDbContext db, CancellationToken ct) =>
        {
            var query = q?.Trim() ?? "";
            if (query.Length is < 2 or > 200)
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["q"] = ["Search text must be 2 to 200 characters."] });
            var limit = Math.Clamp(take ?? 20, 1, MaxTake);

            var userId = principal.GetUserId();
            var projects = db.AccessibleProjects(userId);
            if (projectId is not null) projects = projects.Where(p => p.Id == projectId);
            var projectIds = await projects.Select(p => p.Id).ToArrayAsync(ct);
            if (projectId is not null && projectIds.Length == 0) return Results.NotFound();
            if (projectIds.Length == 0) return Results.Ok(new SearchResponse(query, [], []));

            var options = $"StartSel={MarkStart}, StopSel={MarkEnd}, MaxWords=30, MinWords=10, MaxFragments=2";
            // Interpolated values become SQL parameters; nothing from the request is concatenated into SQL.
            // Column aliases are snake_case because the snake_case naming convention also maps raw query results.
            var incidents = await db.Database.SqlQuery<IncidentHit>($"""
                SELECT i.id AS id, i.project_id AS project_id, p.name AS project_name, i.title AS title,
                       i.status AS status, i.severity AS severity, i.origin AS origin, i.occurred_at AS occurred_at,
                       i.created_at AS created_at, ts_rank(i.search_vector, q) AS rank,
                       ts_headline('english', i.title || ' ' || i.description || ' ' || coalesce(i.resolution_note, ''), q, {options}) AS snippet
                FROM incidents i
                JOIN projects p ON p.id = i.project_id,
                     websearch_to_tsquery('english', {query}) q
                WHERE i.project_id = ANY({projectIds}) AND i.search_vector @@ q
                ORDER BY ts_rank(i.search_vector, q) DESC, i.created_at DESC
                LIMIT {limit}
                """).ToListAsync(ct);

            var evidence = await db.Database.SqlQuery<EvidenceHit>($"""
                SELECT e.id AS id, e.project_id AS project_id, e.incident_id AS incident_id, e.investigation_id AS investigation_id,
                       i.title AS incident_title, e.type AS type, e.title AS title, e.origin AS origin,
                       e.collected_at AS collected_at, ts_rank(e.search_vector, q) AS rank,
                       ts_headline('english', e.title || ' ' || e.summary || ' ' || coalesce(e.excerpt, ''), q, {options}) AS snippet
                FROM evidence e
                JOIN incidents i ON i.id = e.incident_id AND i.project_id = e.project_id,
                     websearch_to_tsquery('english', {query}) q
                WHERE e.project_id = ANY({projectIds}) AND e.search_vector @@ q
                ORDER BY ts_rank(e.search_vector, q) DESC, e.collected_at DESC
                LIMIT {limit}
                """).ToListAsync(ct);

            return Results.Ok(new SearchResponse(query, incidents, evidence));
        }).RequireAuthorization();
    }
}
