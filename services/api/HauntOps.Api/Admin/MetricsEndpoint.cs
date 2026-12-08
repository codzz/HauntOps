using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using HauntOps.Domain;
using HauntOps.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace HauntOps.Api.Admin;

/// <summary>
/// Prometheus metrics for the whole installation, read from the database at scrape time (so the worker's queue, its
/// heartbeats and model usage are covered without a server in the worker). Off unless HAUNTOPS_METRICS_TOKEN is set;
/// then "Authorization: Bearer &lt;token&gt;" is required. Only counts: no names, titles, emails or ids.
/// </summary>
public static class MetricsEndpoint
{
    public const string TokenSetting = "HAUNTOPS_METRICS_TOKEN";
    private static readonly TimeSpan AliveWithin = TimeSpan.FromMinutes(2);

    public static void MapMetricsEndpoint(this WebApplication app)
    {
        app.MapGet("/metrics", async (HttpContext http, HauntOpsDbContext db, CancellationToken ct) =>
        {
            var token = app.Configuration[TokenSetting];
            if (string.IsNullOrWhiteSpace(token)) return Results.NotFound();
            if (!Authorized(http.Request.Headers.Authorization.ToString(), token)) return Results.Unauthorized();
            return Results.Text(await RenderAsync(db, ct), "text/plain; version=0.0.4; charset=utf-8");
        }).AllowAnonymous().ExcludeFromDescription();
    }

    private static bool Authorized(string header, string token)
    {
        if (!header.StartsWith("Bearer ", StringComparison.Ordinal)) return false;
        // Hash both sides so the comparison takes the same time whatever the lengths.
        var given = SHA256.HashData(Encoding.UTF8.GetBytes(header["Bearer ".Length..].Trim()));
        var expected = SHA256.HashData(Encoding.UTF8.GetBytes(token.Trim()));
        return CryptographicOperations.FixedTimeEquals(given, expected);
    }

    private static async Task<string> RenderAsync(HauntOpsDbContext db, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        var jobs = await db.InvestigationJobs.GroupBy(j => j.Status).Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.N, ct);
        var investigations = await db.Investigations.GroupBy(i => i.Status).Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.N, ct);
        var openIncidents = await db.Incidents.CountAsync(i => i.Status != IncidentStatus.Resolved, ct);
        var outboxPending = await db.OutboxMessages.CountAsync(o => o.PublishedAt == null, ct);
        var outboxUndeliverable = await db.OutboxMessages.CountAsync(o => o.PublishedAt == null && o.Attempts >= StatusEndpoints.OutboxMaxAttempts, ct);
        var aliveSince = now - AliveWithin;
        var alive = await db.WorkerHeartbeats.Where(w => w.SeenAt >= aliveSince).Select(w => w.SeenAt).ToListAsync(ct);
        var dayAgo = now.AddDays(-1);
        var calls = await db.ModelUsage.CountAsync(u => u.CreatedAt >= dayAgo, ct);
        var cost = await db.ModelUsage.Where(u => u.CreatedAt >= dayAgo).SumAsync(u => u.Cost, ct) ?? 0m;

        var sb = new StringBuilder();
        void Gauge(string name, string help, IEnumerable<(string Labels, double Value)> values)
        {
            sb.Append("# HELP ").Append(name).Append(' ').Append(help).Append('\n');
            sb.Append("# TYPE ").Append(name).Append(" gauge\n");
            foreach (var (labels, value) in values)
                sb.Append(name).Append(labels).Append(' ').Append(value.ToString(CultureInfo.InvariantCulture)).Append('\n');
        }
        static string L(string key, string value) => $"{{{key}=\"{value}\"}}";

        Gauge("hauntops_jobs", "Investigation jobs by status.",
            Enum.GetValues<JobStatus>().Select(s => (L("status", s.ToString()), (double)jobs.GetValueOrDefault(s))));
        Gauge("hauntops_investigations", "Investigations by status.",
            Enum.GetValues<InvestigationStatus>().Select(s => (L("status", s.ToString()), (double)investigations.GetValueOrDefault(s))));
        Gauge("hauntops_incidents_open", "Incidents that are not resolved.", [("", openIncidents)]);
        Gauge("hauntops_outbox_pending", "Live-update messages not delivered yet.", [("", outboxPending)]);
        Gauge("hauntops_outbox_undeliverable", "Live-update messages that used all their attempts.", [("", outboxUndeliverable)]);
        Gauge("hauntops_workers_alive", "Workers with a heartbeat in the last two minutes.", [("", alive.Count)]);
        Gauge("hauntops_worker_heartbeat_age_seconds", "Seconds since the oldest live worker's heartbeat (0 when none).",
            [("", alive.Count == 0 ? 0 : Math.Round((now - alive.Min()).TotalSeconds, 1))]);
        Gauge("hauntops_model_calls_24h", "Live model calls in the last 24 hours.", [("", calls)]);
        Gauge("hauntops_model_cost_24h", "Known cost of model calls in the last 24 hours, in the price unit administrators entered.", [("", (double)cost)]);
        Gauge("hauntops_build_info", "The running HauntOps version.", [(L("version", StatusEndpoints.Version), 1)]);
        return sb.ToString();
    }
}
