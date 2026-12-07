using System.Security.Claims;
using HauntOps.Api.Auth;
using HauntOps.Domain;
using HauntOps.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace HauntOps.Api.Models;

/// <summary>Cost is null when no call in the group has a known cost; CallsWithoutCost counts calls whose cost is unknown.</summary>
public record UsageTotals(int Calls, long InputTokens, long OutputTokens, decimal? Cost, int CallsWithoutCost);

public record UsageByModel(string Provider, string Model, string? ProfileName, int Calls, long InputTokens, long OutputTokens,
    decimal? Cost, int CallsWithoutCost);

public record UsageByProject(Guid ProjectId, string ProjectName, int Calls, long InputTokens, long OutputTokens, decimal? Cost,
    int CallsWithoutCost);

public record UsageReport(int Days, DateTimeOffset Since, UsageTotals Totals, List<UsageByModel> ByModel, List<UsageByProject> ByProject);

/// <summary>Model calls, tokens and cost over the last N days, from the rows the worker writes per live model call.</summary>
public static class ModelUsageEndpoints
{
    public const int DefaultDays = 30;
    public const int MaxDays = 365;

    public static void MapModelUsageEndpoints(this WebApplication app)
    {
        app.MapGet("/api/v1/admin/model/usage", async (int? days, HauntOpsDbContext db, CancellationToken ct) =>
            await ReportAsync(db, db.ModelUsage, days, ct)).RequireAdmin();

        app.MapGet("/api/v1/projects/{id:guid}/model/usage", async (Guid id, int? days, ClaimsPrincipal principal, HauntOpsDbContext db,
            CancellationToken ct) =>
        {
            var userId = principal.GetUserId();
            if (!await db.ProjectMembers.AnyAsync(m => m.ProjectId == id && m.UserId == userId, ct)) return Results.NotFound();
            return await ReportAsync(db, db.ModelUsage.Where(u => u.ProjectId == id), days, ct);
        }).RequireAuthorization();
    }

    private static async Task<IResult> ReportAsync(HauntOpsDbContext db, IQueryable<ModelUsage> scope, int? days, CancellationToken ct)
    {
        var window = days ?? DefaultDays;
        if (window is < 1 or > MaxDays)
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["days"] = [$"Choose between 1 and {MaxDays} days."] });
        var since = DateTimeOffset.UtcNow.AddDays(-window);
        var rows = scope.Where(u => u.CreatedAt >= since);

        var byModel = await rows.GroupBy(u => new { u.Provider, u.Model, u.ProfileName }).Select(g => new
        {
            g.Key.Provider, g.Key.Model, g.Key.ProfileName, Calls = g.Count(),
            In = g.Sum(u => (long?)u.InputTokens) ?? 0, Out = g.Sum(u => (long?)u.OutputTokens) ?? 0,
            Cost = g.Sum(u => u.Cost), Known = g.Count(u => u.Cost != null)
        }).ToListAsync(ct);

        var byProject = await rows.GroupBy(u => u.ProjectId).Select(g => new
        {
            ProjectId = g.Key, Calls = g.Count(),
            In = g.Sum(u => (long?)u.InputTokens) ?? 0, Out = g.Sum(u => (long?)u.OutputTokens) ?? 0,
            Cost = g.Sum(u => u.Cost), Known = g.Count(u => u.Cost != null)
        }).ToListAsync(ct);
        var ids = byProject.Select(p => p.ProjectId).ToList();
        var names = await db.Projects.Where(p => ids.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.Name, ct);

        var known = byModel.Sum(m => m.Known);
        var totals = new UsageTotals(byModel.Sum(m => m.Calls), byModel.Sum(m => m.In), byModel.Sum(m => m.Out),
            known == 0 ? null : byModel.Sum(m => m.Cost ?? 0), byModel.Sum(m => m.Calls - m.Known));

        return Results.Ok(new UsageReport(window, since, totals,
            byModel.Select(m => new UsageByModel(m.Provider, m.Model, m.ProfileName, m.Calls, m.In, m.Out, m.Known == 0 ? null : m.Cost,
                    m.Calls - m.Known))
                .OrderByDescending(m => m.Cost ?? 0).ThenByDescending(m => m.Calls).ThenBy(m => m.Model, StringComparer.Ordinal).ToList(),
            byProject.Select(p => new UsageByProject(p.ProjectId, names.GetValueOrDefault(p.ProjectId, "(deleted project)"), p.Calls, p.In,
                    p.Out, p.Known == 0 ? null : p.Cost, p.Calls - p.Known))
                .OrderByDescending(p => p.Cost ?? 0).ThenByDescending(p => p.Calls).ToList()));
    }
}
