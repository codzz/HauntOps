using System.Security.Claims;
using System.Text;
using System.Text.Json;
using HauntOps.Api.Approvals;
using HauntOps.Api.Auth;
using HauntOps.Domain;
using HauntOps.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace HauntOps.Api.Investigations;

/// <summary>
/// Markdown is the current text: the latest edit, or the generated text when nobody edited it (RevisionId null).
/// Content is always the worker's structured report.
/// </summary>
public record ReportDto(Guid Id, Guid IncidentId, Guid InvestigationId, DataOrigin Origin, DateTimeOffset CreatedAt, JsonElement Content,
    string Markdown, Guid? RevisionId, string? EditedBy, DateTimeOffset? EditedAt, int RevisionCount);

public record SaveReportMarkdownRequest(string? Markdown, Guid? BaseRevisionId);
public record ReportRevisionDto(Guid? Id, string? EditedBy, DateTimeOffset EditedAt, int Length);
public record ReportTextDto(string Markdown);

/// <summary>
/// Incident reports written by the worker's report stage (contracts/incident-report.schema.json), and their edits.
/// Project members edit the Markdown; each save is a revision, and the generated version is never changed.
/// </summary>
public static class ReportEndpoints
{
    public const int MaxMarkdown = 200_000;

    public static void MapReportEndpoints(this WebApplication app)
    {
        // Latest report of the incident, or of one investigation. 204 when none was generated yet.
        app.MapGet("/api/v1/incidents/{id:guid}/report", async (Guid id, Guid? investigationId, ClaimsPrincipal principal, HauntOpsDbContext db, CancellationToken ct) =>
        {
            var (visible, report) = await FindAsync(db, principal.GetUserId(), id, investigationId, ct);
            if (!visible) return Results.NotFound();
            return report is null ? Results.NoContent() : Results.Ok(await ToDtoAsync(db, report, ct));
        }).RequireAuthorization();

        app.MapGet("/api/v1/incidents/{id:guid}/report.md", async (Guid id, Guid? investigationId, string? version, ClaimsPrincipal principal,
            HauntOpsDbContext db, CancellationToken ct) =>
        {
            var (visible, report) = await FindAsync(db, principal.GetUserId(), id, investigationId, ct);
            if (!visible || report is null) return Results.NotFound();
            var text = version == "generated" ? report.Markdown : (await Latest(db, report.Id).FirstOrDefaultAsync(ct))?.Markdown ?? report.Markdown;
            // Served as a download with a text type, so a browser never renders the untrusted content as HTML.
            return Results.File(Encoding.UTF8.GetBytes(text), "text/markdown; charset=utf-8", $"incident-report-{report.IncidentId:N}.md");
        }).RequireAuthorization();

        app.MapPut("/api/v1/incidents/{id:guid}/report/markdown", async (Guid id, Guid? investigationId, SaveReportMarkdownRequest request,
            ClaimsPrincipal principal, HauntOpsDbContext db, CancellationToken ct) =>
        {
            var userId = principal.GetUserId();
            var (visible, report) = await FindAsync(db, userId, id, investigationId, ct);
            if (!visible || report is null) return Results.NotFound();
            var markdown = request.Markdown ?? "";
            if (string.IsNullOrWhiteSpace(markdown) || markdown.Length > MaxMarkdown)
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["markdown"] = [$"Enter the report text (at most {MaxMarkdown:N0} characters)."] });

            await using var tx = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, ct);
            var latest = await Latest(db, report.Id).Select(r => (Guid?)r.Id).FirstOrDefaultAsync(ct);
            if (latest != request.BaseRevisionId)
                return Results.Problem("Someone else changed this report while you were editing. Reload it, then make your change again.",
                    statusCode: StatusCodes.Status409Conflict);

            var name = await db.Users.Where(u => u.Id == userId).Select(u => u.DisplayName).FirstAsync(ct);
            var revision = new ReportRevision
            {
                Id = Guid.NewGuid(), ReportId = report.Id, ProjectId = report.ProjectId, Markdown = markdown, EditedBy = userId,
                EditedByName = name, CreatedAt = DateTimeOffset.UtcNow
            };
            db.ReportRevisions.Add(revision);
            Audit.Record(db, principal, report.ProjectId, "report.edited", "report", report.Id,
                new { incidentId = report.IncidentId, revisionId = revision.Id, length = markdown.Length, previousRevisionId = latest });
            try
            {
                await db.SaveChangesAsync(ct);
                await tx.CommitAsync(ct);
            }
            catch (Exception ex) when (IsConflict(ex))
            {
                return Results.Problem("Someone else changed this report while you were editing. Reload it, then make your change again.",
                    statusCode: StatusCodes.Status409Conflict);
            }
            return Results.Ok(await ToDtoAsync(db, report, ct));
        }).RequireAuthorization().RequireRateLimiting("actions");

        app.MapGet("/api/v1/incidents/{id:guid}/report/revisions", async (Guid id, Guid? investigationId, ClaimsPrincipal principal,
            HauntOpsDbContext db, CancellationToken ct) =>
        {
            var (visible, report) = await FindAsync(db, principal.GetUserId(), id, investigationId, ct);
            if (!visible || report is null) return Results.NotFound();
            var edits = await Latest(db, report.Id).Select(r => new ReportRevisionDto(r.Id, r.EditedByName, r.CreatedAt, r.Markdown.Length)).ToListAsync(ct);
            return Results.Ok(edits.Append(new ReportRevisionDto(null, null, report.CreatedAt, report.Markdown.Length)));
        }).RequireAuthorization();

        app.MapGet("/api/v1/incidents/{id:guid}/report/revisions/{revision}", async (Guid id, string revision, Guid? investigationId,
            ClaimsPrincipal principal, HauntOpsDbContext db, CancellationToken ct) =>
        {
            var (visible, report) = await FindAsync(db, principal.GetUserId(), id, investigationId, ct);
            if (!visible || report is null) return Results.NotFound();
            if (revision == "generated") return Results.Ok(new ReportTextDto(report.Markdown));
            if (!Guid.TryParse(revision, out var revisionId)) return Results.NotFound();
            var text = await db.ReportRevisions.Where(r => r.Id == revisionId && r.ReportId == report.Id).Select(r => r.Markdown).FirstOrDefaultAsync(ct);
            return text is null ? Results.NotFound() : Results.Ok(new ReportTextDto(text));
        }).RequireAuthorization();
    }

    /// <summary>
    /// A serializable transaction lost to a concurrent save. PostgreSQL may report it at the INSERT (wrapped by EF Core) or
    /// at COMMIT (raw), as a serialization failure or a deadlock.
    /// </summary>
    public static bool IsConflict(Exception ex) =>
        (ex as Npgsql.PostgresException ?? ex.InnerException as Npgsql.PostgresException)?.SqlState
            is Npgsql.PostgresErrorCodes.SerializationFailure or Npgsql.PostgresErrorCodes.DeadlockDetected;

    private static IQueryable<ReportRevision> Latest(HauntOpsDbContext db, Guid reportId) =>
        db.ReportRevisions.Where(r => r.ReportId == reportId).OrderByDescending(r => r.CreatedAt).ThenByDescending(r => r.Id);

    private static async Task<ReportDto> ToDtoAsync(HauntOpsDbContext db, IncidentReport report, CancellationToken ct)
    {
        var latest = await Latest(db, report.Id).FirstOrDefaultAsync(ct);
        var count = await db.ReportRevisions.CountAsync(r => r.ReportId == report.Id, ct);
        return new ReportDto(report.Id, report.IncidentId, report.InvestigationId, report.Origin, report.CreatedAt,
            JsonDocument.Parse(report.Content).RootElement.Clone(), latest?.Markdown ?? report.Markdown, latest?.Id, latest?.EditedByName,
            latest?.CreatedAt, count);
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
