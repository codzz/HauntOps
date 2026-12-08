using System.Reflection;
using HauntOps.Api.Auth;
using HauntOps.Domain;
using HauntOps.Infrastructure.Persistence;
using HauntOps.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;

namespace HauntOps.Api.Admin;

public record WorkerStatusDto(string WorkerId, string Version, string ModelMode, bool? SandboxReachable, DateTimeOffset StartedAt,
    DateTimeOffset SeenAt, bool Healthy);

public record ModelStatusDto(string Source, string Mode, string? Provider, string? Model, IntegrationStatus? Status, string? LastCheckResult);

public record SystemStatusDto(string Version, string Profile, bool EncryptionKeyConfigured, IReadOnlyList<WorkerStatusDto> Workers,
    ModelStatusDto Model, IReadOnlyDictionary<string, int> Jobs, int LiveUpdatesWaiting, int LiveUpdatesUndeliverable,
    DateTimeOffset CheckedAt);

/// <summary>
/// One page for administrators to see whether HauntOps is working: the API's version, every worker that reported in
/// recently (with its model mode and whether it can reach the test sandbox), the model, the job queue and live updates.
/// </summary>
public static class StatusEndpoints
{
    /// <summary>A worker that has not reported for this long is shown as not responding (it reports every 30 s).</summary>
    public static readonly TimeSpan WorkerTimeout = TimeSpan.FromSeconds(90);
    // Must match OutboxPublisher.MaxAttempts.
    public const int OutboxMaxAttempts = HauntOps.Api.Realtime.OutboxPublisher.MaxAttempts;

    public static string Version { get; } =
        typeof(StatusEndpoints).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "unknown";

    public static void MapStatusEndpoints(this WebApplication app, string profile)
    {
        app.MapGet("/api/v1/admin/status", async (HauntOpsDbContext db, SecretProtector protector, CancellationToken ct) =>
        {
            var now = DateTimeOffset.UtcNow;
            var workers = await db.WorkerHeartbeats.AsNoTracking()
                .Where(w => w.SeenAt > now.AddDays(-1)).OrderByDescending(w => w.SeenAt).ToListAsync(ct);
            var stored = await db.ModelSettings.AsNoTracking().FirstOrDefaultAsync(ct);
            var envMode = (app.Configuration["HAUNTOPS_MODEL_MODE"] ?? "replay").Trim().ToLowerInvariant() == "live" ? "live" : "replay";
            var model = stored is null
                ? new ModelStatusDto("environment", envMode, NullIfEmpty(app.Configuration["HAUNTOPS_MODEL_PROVIDER"]),
                    NullIfEmpty(app.Configuration["HAUNTOPS_MODEL_NAME"]), null, null)
                : new ModelStatusDto("database", stored.Mode, stored.Provider, stored.Model, stored.Status, stored.LastCheckResult);
            var jobCounts = await db.InvestigationJobs.GroupBy(j => j.Status).Select(g => new { g.Key, Count = g.Count() }).ToListAsync(ct);
            var jobs = Enum.GetValues<JobStatus>().ToDictionary(s => s.ToString(), s => jobCounts.FirstOrDefault(c => c.Key == s)?.Count ?? 0);
            var waiting = await db.OutboxMessages.CountAsync(o => o.PublishedAt == null && o.Attempts < OutboxMaxAttempts, ct);
            var undeliverable = await db.OutboxMessages.CountAsync(o => o.PublishedAt == null && o.Attempts >= OutboxMaxAttempts, ct);
            return Results.Ok(new SystemStatusDto(Version, profile, protector.IsConfigured,
                workers.Select(w => new WorkerStatusDto(w.WorkerId, w.Version, w.ModelMode, w.SandboxReachable, w.StartedAt, w.SeenAt,
                    now - w.SeenAt <= WorkerTimeout)).ToList(),
                model, jobs, waiting, undeliverable, now));
        }).RequireAdmin();

        // Undeliverable live updates become due again; the publisher tries them from the start.
        app.MapPost("/api/v1/admin/live-updates/retry", async (System.Security.Claims.ClaimsPrincipal principal, HauntOpsDbContext db, CancellationToken ct) =>
        {
            var retried = await db.OutboxMessages.Where(o => o.PublishedAt == null && o.Attempts >= OutboxMaxAttempts)
                .ExecuteUpdateAsync(s => s.SetProperty(o => o.Attempts, 0).SetProperty(o => o.NextAttemptAt, (DateTimeOffset?)null), ct);
            HauntOps.Api.Approvals.Audit.Record(db, principal, null, "live_updates.retried", "outbox", null, new { retried });
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { retried });
        }).RequireAdmin().RequireRateLimiting("actions");
    }

    private static string? NullIfEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;
}
