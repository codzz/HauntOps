using System.Buffers.Text;
using System.Globalization;
using System.Security.Claims;
using System.Text;
using HauntOps.Api.Auth;
using HauntOps.Api.Detection;
using HauntOps.Domain;
using HauntOps.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace HauntOps.Api.Logs;

public record LogSearchItem(Guid Id, DateTimeOffset LoggedAt, string Level, string Service, string Source, string Message,
    string? RequestId, string? TraceId, DataOrigin Origin);

/// <summary>One page, newest first. <c>NextCursor</c> is null when the time range holds nothing older.</summary>
public record LogSearchPage(IReadOnlyList<LogSearchItem> Items, string? NextCursor, DateTimeOffset From, DateTimeOffset To);

/// <summary>
/// Searches the log records a project has stored. It never asks a connected log source. Every search is bounded by a time
/// range, so it reads one part of the (project, time) index, and by a time limit.
/// </summary>
public static class LogSearchEndpoints
{
    public const int DefaultTake = 100;
    public const int MaxTake = 200;
    public const int MaxTextLength = 200;
    public static readonly TimeSpan DefaultRange = TimeSpan.FromHours(24);
    public static readonly TimeSpan MaxRange = TimeSpan.FromDays(31);
    private const int BatchSize = MaxTake + 1;
    /// <summary>How many batches one request may read when redaction hides matches. The next page continues from there.</summary>
    private const int MaxBatches = 10;

    private sealed record Search(string? Text, string? Service, LogSeverity[]? Levels, DateTimeOffset From, DateTimeOffset To,
        (DateTimeOffset At, Guid Id)? After, int Take);

    public static void MapLogSearchEndpoints(this WebApplication app)
    {
        var timeout = TimeSpan.FromSeconds(Math.Max(1, app.Configuration.GetValue("Logs:SearchTimeoutSeconds", 10)));

        app.MapGet("/api/v1/projects/{id:guid}/logs", async (Guid id, string? q, string? service, string? level, DateTimeOffset? from,
            DateTimeOffset? to, string? cursor, int? take, ClaimsPrincipal principal, HauntOpsDbContext db, CancellationToken ct) =>
        {
            // Access first, so another project's id cannot be probed through validation answers.
            if (!await db.AccessibleProjects(principal.GetUserId()).AnyAsync(p => p.Id == id, ct)) return Results.NotFound();
            var (search, errors) = Parse(q, service, level, from, to, cursor, take, DateTimeOffset.UtcNow);
            if (search is null) return Results.ValidationProblem(errors);

            db.Database.SetCommandTimeout(timeout);
            try
            {
                return Results.Ok(await RunAsync(db, id, search, ct));
            }
            catch (Exception ex) when (IsTimeout(ex))
            {
                return Results.Problem("The search took too long and was stopped. Choose a shorter time range or a service.",
                    statusCode: StatusCodes.Status503ServiceUnavailable);
            }
        }).RequireAuthorization().RequireRateLimiting("log-search");
    }

    private static async Task<LogSearchPage> RunAsync(HauntOpsDbContext db, Guid projectId, Search search, CancellationToken ct)
    {
        var query = db.LogRecords.AsNoTracking().Where(l => l.ProjectId == projectId && l.LoggedAt >= search.From && l.LoggedAt <= search.To);
        if (search.Service is { } service)
        {
            // Records keep the name the service had when they were stored.
            var previous = await db.ProjectServices.Where(s => s.ProjectId == projectId && s.Name == service).Select(s => s.PreviousNames).FirstOrDefaultAsync(ct);
            string[] names = [service, .. previous ?? []];
            query = query.Where(l => names.Contains(l.Service));
        }
        if (search.Levels is { } levels) query = query.Where(l => levels.Contains(l.Level));
        if (search.Text is { } text)
        {
            var pattern = "%" + text.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";
            query = query.Where(l => EF.Functions.ILike(l.Message, pattern, "\\") || l.RequestId == text || l.TraceId == text);
        }

        var items = new List<LogSearchItem>();
        var after = search.After;
        for (var batch = 0; batch < MaxBatches; batch++)
        {
            var page = query;
            if (after is { } a)
                page = page.Where(l => EF.Functions.LessThan(ValueTuple.Create(l.LoggedAt, l.Id), ValueTuple.Create(a.At, a.Id)));
            var rows = await page.OrderByDescending(l => l.LoggedAt).ThenByDescending(l => l.Id).Take(BatchSize)
                .Select(l => new { l.Id, l.LoggedAt, l.Level, l.Service, l.Source, l.Message, l.RequestId, l.TraceId, l.Origin })
                .ToListAsync(ct);
            foreach (var l in rows)
            {
                var item = new LogSearchItem(l.Id, l.LoggedAt, DetectionLevels.Name(l.Level), l.Service, l.Source, DetectionReadEndpoints.Redact(l.Message),
                    l.RequestId is null ? null : DetectionReadEndpoints.Redact(l.RequestId),
                    l.TraceId is null ? null : DetectionReadEndpoints.Redact(l.TraceId), l.Origin);
                // Records are stored as received, so the database also matches text that redaction hides. Returning such a
                // record would confirm a guessed secret; only what the reader can see counts as a match.
                if (search.Text is { } wanted && !Shows(item, wanted)) continue;
                if (items.Count == search.Take)
                {
                    var last = items[^1];
                    return new LogSearchPage(items, Encode(last.LoggedAt, last.Id), search.From, search.To);
                }
                items.Add(item);
            }
            if (rows.Count < BatchSize) return new LogSearchPage(items, null, search.From, search.To);
            after = (rows[^1].LoggedAt, rows[^1].Id);
        }
        return new LogSearchPage(items, Encode(after!.Value.At, after.Value.Id), search.From, search.To);
    }

    private static bool Shows(LogSearchItem item, string text) =>
        item.Message.Contains(text, StringComparison.OrdinalIgnoreCase) || item.RequestId == text || item.TraceId == text;

    private static (Search? Search, Dictionary<string, string[]> Errors) Parse(string? q, string? service, string? level,
        DateTimeOffset? from, DateTimeOffset? to, string? cursor, int? take, DateTimeOffset now)
    {
        var errors = new Dictionary<string, string[]>();
        var text = string.IsNullOrWhiteSpace(q) ? null : q.Trim();
        if (text is { Length: > MaxTextLength }) errors["q"] = [$"Search text must be {MaxTextLength} characters or fewer."];
        // PostgreSQL text cannot hold a NUL character, so no record can match one.
        if (text?.Contains('\0') == true || service?.Contains('\0') == true) errors["q"] = ["The search contains a character that logs cannot hold."];

        LogSeverity[]? levels = null;
        if (!string.IsNullOrEmpty(level))
        {
            var minimum = Enum.GetValues<LogSeverity>().Cast<LogSeverity?>().FirstOrDefault(l => DetectionLevels.Name(l!.Value) == level);
            if (minimum is null) errors["level"] = ["Level must be one of trace, debug, info, warn, error, fatal."];
            else levels = [.. Enum.GetValues<LogSeverity>().Where(l => l >= minimum)];
        }

        var end = (to ?? now).ToUniversalTime();
        var start = (from ?? end.Subtract(end - DateTimeOffset.MinValue > DefaultRange ? DefaultRange : TimeSpan.Zero)).ToUniversalTime();
        if (start > end) errors["from"] = ["The start of the time range is after its end."];
        else if (end - start > MaxRange) errors["from"] = [$"The time range must be {MaxRange.Days} days or shorter."];
        if (take is < 1 or > MaxTake) errors["take"] = [$"Take must be from 1 to {MaxTake}."];
        var after = Decode(cursor);
        if (!string.IsNullOrEmpty(cursor) && after is null) errors["cursor"] = ["The cursor is not one this search returned."];

        return errors.Count > 0
            ? (null, errors)
            : (new Search(text, string.IsNullOrWhiteSpace(service) ? null : service.Trim(), levels, start, end, after, take ?? DefaultTake), errors);
    }

    private static string Encode(DateTimeOffset at, Guid id) =>
        Base64Url.EncodeToString(Encoding.UTF8.GetBytes($"{at.UtcTicks.ToString(CultureInfo.InvariantCulture)}|{id:N}"));

    private static (DateTimeOffset At, Guid Id)? Decode(string? cursor)
    {
        if (string.IsNullOrEmpty(cursor) || cursor.Length > 200 || !Base64Url.IsValid(cursor)) return null;
        var parts = Encoding.UTF8.GetString(Base64Url.DecodeFromChars(cursor)).Split('|');
        return parts.Length == 2 && long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var ticks)
            && ticks <= DateTimeOffset.MaxValue.UtcTicks && Guid.TryParseExact(parts[1], "N", out var id)
            ? (new DateTimeOffset(ticks, TimeSpan.Zero), id) : null;
    }

    private static bool IsTimeout(Exception? ex) => ex switch
    {
        null => false,
        NpgsqlException { InnerException: TimeoutException } => true,
        _ => IsTimeout(ex.InnerException)
    };
}
