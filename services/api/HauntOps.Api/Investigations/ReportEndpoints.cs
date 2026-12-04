using System.Security.Claims;
using System.Text;
using System.Text.Json;
using HauntOps.Api.Auth;
using HauntOps.Domain;
using HauntOps.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace HauntOps.Api.Investigations;

public record ReportDto(Guid Id, Guid IncidentId, Guid InvestigationId, DataOrigin Origin, DateTimeOffset CreatedAt, JsonElement Content);

/// <summary>Incident reports written by the worker's report stage (contracts/incident-report.schema.json).</summary>
public static class ReportEndpoints
{
    public static void MapReportEndpoints(this WebApplication app)
    {
        // Latest report of the incident, or of one investigation. 204 when none was generated yet.
        app.MapGet("/api/v1/incidents/{id:guid}/report", async (Guid id, Guid? investigationId, ClaimsPrincipal principal, HauntOpsDbContext db, CancellationToken ct) =>
        {
            var (visible, report) = await FindAsync(db, principal.GetUserId(), id, investigationId, ct);
            if (!visible) return Results.NotFound();
            return report is null
                ? Results.NoContent()
                : Results.Ok(new ReportDto(report.Id, report.IncidentId, report.InvestigationId, report.Origin, report.CreatedAt,
                    JsonDocument.Parse(report.Content).RootElement.Clone()));
        }).RequireAuthorization();

        app.MapGet("/api/v1/incidents/{id:guid}/report.md", async (Guid id, Guid? investigationId, ClaimsPrincipal principal, HauntOpsDbContext db, CancellationToken ct) =>
        {
            var (visible, report) = await FindAsync(db, principal.GetUserId(), id, investigationId, ct);
            if (!visible || report is null) return Results.NotFound();
            // Served as a download with a text type, so a browser never renders the untrusted content as HTML.
            return Results.File(Encoding.UTF8.GetBytes(report.Markdown), "text/markdown; charset=utf-8",
                $"incident-report-{report.IncidentId:N}.md");
        }).RequireAuthorization();
    }

    private static async Task<(bool Visible, IncidentReport? Report)> FindAsync(
        HauntOpsDbContext db, Guid userId, Guid incidentId, Guid? investigationId, CancellationToken ct)
    {
        var visible = await db.Incidents.AnyAsync(i => i.Id == incidentId && db.AccessibleProjects(userId).Any(p => p.Id == i.ProjectId), ct);
        if (!visible) return (false, null);
        var query = db.IncidentReports.Where(r => r.IncidentId == incidentId && db.AccessibleProjects(userId).Any(p => p.Id == r.ProjectId));
        if (investigationId is not null) query = query.Where(r => r.InvestigationId == investigationId);
        return (true, await query.OrderByDescending(r => r.CreatedAt).FirstOrDefaultAsync(ct));
    }
}
