using HauntOps.Api.Lists;
using HauntOps.Domain;
using HauntOps.Infrastructure.Persistence;

namespace HauntOps.Api.Incidents;

/// <summary>
/// Sort allow-list for <c>GET /api/v1/incidents</c>. Every order ends with created time descending, then id ascending,
/// so paging is a partition even when sort values tie. Severity and status are stored as text, so they are ordered by
/// rank (a SQL <c>CASE</c>), not alphabetically.
/// </summary>
public static class IncidentListSort
{
    public const string Fallback = "createdAt";

    public static IReadOnlyList<SortOption<Incident>> Options(HauntOpsDbContext db) =>
    [
        new(Fallback, true, (q, desc) => q.OrderByDirection(i => i.CreatedAt, desc).ThenBy(i => i.Id)),
        new("title", false, (q, desc) => Tiebreak(q.OrderByDirection(i => i.Title.ToLower(), desc))),
        new("severity", true, (q, desc) => Tiebreak(q.OrderByDirection(i =>
            i.Severity == IncidentSeverity.Critical ? 3
            : i.Severity == IncidentSeverity.High ? 2
            : i.Severity == IncidentSeverity.Medium ? 1
            : 0, desc))),
        new("status", false, (q, desc) => Tiebreak(q.OrderByDirection(i =>
            i.Status == IncidentStatus.Open ? 0
            : i.Status == IncidentStatus.Investigating ? 1
            : 2, desc))),
        new("project", false, (q, desc) => Tiebreak(q.OrderByDirection(i =>
            db.Projects.Where(p => p.Id == i.ProjectId).Select(p => p.Name.ToLower()).First(), desc)))
    ];

    private static IOrderedQueryable<Incident> Tiebreak(IOrderedQueryable<Incident> query) =>
        query.ThenByDescending(i => i.CreatedAt).ThenBy(i => i.Id);
}
