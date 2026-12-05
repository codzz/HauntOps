using System.Security.Claims;
using System.Text.Json;
using HauntOps.Api.Auth;
using HauntOps.Api.Lists;
using HauntOps.Domain;
using HauntOps.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace HauntOps.Api.Investigations;

public record TestRunDto(
    Guid Id, Guid InvestigationId, string CommitSha, string Role, string Runner, string Target, TestRunStatus Status,
    int? ExitCode, int DurationMs, int? Passed, int? Failed, int? Skipped, int? Total, JsonElement FailedTests,
    string OutputTail, JsonElement Limitations, DataOrigin Origin, DateTimeOffset CreatedAt);

/// <summary>Sandbox test runs of an investigation. Written by the worker; read-only here.</summary>
public static class TestRunEndpoints
{
    private const int MaxItems = 50;

    public static void MapTestRunEndpoints(this WebApplication app)
    {
        app.MapGet("/api/v1/investigations/{id:guid}/test-runs", async (Guid id, ClaimsPrincipal principal, HauntOpsDbContext db, HttpResponse response, CancellationToken ct) =>
        {
            var userId = principal.GetUserId();
            var visible = await db.Investigations.AnyAsync(i => i.Id == id && db.AccessibleProjects(userId).Any(p => p.Id == i.ProjectId), ct);
            if (!visible) return Results.NotFound();
            var query = db.TestRuns.Where(r => r.InvestigationId == id && db.AccessibleProjects(userId).Any(p => p.Id == r.ProjectId));
            var rows = await query.OrderBy(r => r.CreatedAt).ThenBy(r => r.Id).Take(MaxItems).ToListAsync(ct);
            ListQuery.SetTotal(response, rows.Count < MaxItems ? rows.Count : await query.CountAsync(ct));
            return Results.Ok(rows.Select(r => new TestRunDto(
                r.Id, r.InvestigationId, r.CommitSha, r.Role, r.Runner, r.Target, r.Status, r.ExitCode, r.DurationMs,
                r.Passed, r.Failed, r.Skipped, r.Total, Parse(r.FailedTests), r.OutputTail, Parse(r.Limitations), r.Origin, r.CreatedAt)));
        }).RequireAuthorization();
    }

    private static JsonElement Parse(string json) => JsonDocument.Parse(json).RootElement.Clone();
}
