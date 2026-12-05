using System.Security.Claims;
using System.Text.Json;
using HauntOps.Api.Approvals;
using HauntOps.Api.Auth;
using HauntOps.Domain;
using HauntOps.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace HauntOps.Api.Detection;

/// <summary>
/// Per-project settings and status of the log detector, which opens incidents from stored log records. Members read;
/// owners change the settings. Non-members get 404, the same answer as for a project that does not exist.
/// </summary>
public static class DetectionEndpoints
{
    public const long MaxBodyBytes = 4 * 1024;
    public const int MinThreshold = 2, MaxThreshold = 10000;
    public const int MinWindowMinutes = 1, MaxWindowMinutes = 60;
    public const int MinLookBackHours = 0, MaxLookBackHours = 168;
    public const int MinCooldownMinutes = 0, MaxCooldownMinutes = 1440;

    private static readonly string[] Fields = ["enabled", "minimumLevel", "threshold", "windowMinutes", "lookBackHours", "cooldownMinutes"];
    private static readonly HashSet<string> Allowed = [.. Fields];
    private static readonly Dictionary<string, LogSeverity> Levels = new(StringComparer.Ordinal)
    {
        ["warn"] = LogSeverity.Warn, ["error"] = LogSeverity.Error, ["fatal"] = LogSeverity.Fatal
    };

    public static void MapDetectionEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/v1/projects/{id:guid}/detection").RequireAuthorization();

        group.MapGet("/settings", async (Guid id, ClaimsPrincipal principal, HauntOpsDbContext db, CancellationToken ct) =>
        {
            if (await RoleOf(db, id, principal.GetUserId(), ct) is null) return Results.NotFound();
            var settings = await db.DetectionSettings.AsNoTracking().FirstOrDefaultAsync(s => s.ProjectId == id, ct);
            var state = await db.DetectorStates.AsNoTracking().FirstOrDefaultAsync(s => s.ProjectId == id, ct);
            return Results.Ok(new DetectionOverviewDto(ToDto(settings), ToDto(state)));
        });

        group.MapGet("/status", async (Guid id, ClaimsPrincipal principal, HauntOpsDbContext db, CancellationToken ct) =>
        {
            if (await RoleOf(db, id, principal.GetUserId(), ct) is null) return Results.NotFound();
            var state = await db.DetectorStates.AsNoTracking().FirstOrDefaultAsync(s => s.ProjectId == id, ct);
            return Results.Ok(ToDto(state));
        });

        group.MapPut("/settings", async (Guid id, HttpRequest http, ClaimsPrincipal principal, HauntOpsDbContext db, CancellationToken ct) =>
        {
            var userId = principal.GetUserId();
            // Access first, so another project's settings cannot be probed through validation answers.
            var role = await RoleOf(db, id, userId, ct);
            if (role is null) return Results.NotFound();
            if (role != ProjectRole.Owner)
                return Results.Problem("Only project owners can change log detection settings.", statusCode: StatusCodes.Status403Forbidden);

            var body = await ReadBodyAsync(http, ct);
            if (body is null)
                return Results.Problem($"The request body must be {MaxBodyBytes} bytes or fewer.", statusCode: StatusCodes.Status413PayloadTooLarge);
            var (request, errors) = Parse(body);
            if (errors.Count > 0) return Results.ValidationProblem(errors);

            var stored = await db.DetectionSettings.FirstOrDefaultAsync(s => s.ProjectId == id, ct);
            var current = stored ?? new DetectionSettings { ProjectId = id }; // an absent row means the defaults
            var changes = Diff(current, request!);
            var state = await db.DetectorStates.FirstOrDefaultAsync(s => s.ProjectId == id, ct);
            if (changes.Count == 0) return Results.Ok(new DetectionOverviewDto(ToDto(stored), ToDto(state)));

            var now = DateTimeOffset.UtcNow;
            var turnedOn = !current.Enabled && request!.Enabled;
            current.Enabled = request!.Enabled;
            current.MinimumLevel = request.MinimumLevel;
            current.Threshold = request.Threshold;
            current.WindowMinutes = request.WindowMinutes;
            current.LookBackHours = request.LookBackHours;
            current.CooldownMinutes = request.CooldownMinutes;
            current.UpdatedAt = now;
            current.UpdatedBy = userId;
            if (stored is null) db.DetectionSettings.Add(current);

            // Off to on: the next claimed cycle starts a new look-back scan over logs stored before this moment.
            // On to off changes no incident; the worker reads `enabled` and stops within one cycle.
            if (turnedOn)
            {
                if (state is null)
                {
                    state = new DetectorState { ProjectId = id };
                    db.DetectorStates.Add(state);
                }
                state.LookBackDue = true;
                state.LookBackUntil = now;
                state.LookBackState = LookBackState.NotStarted;
                state.LookBackFrom = null;
                state.LookBackCursorLoggedAt = null;
                state.LookBackCursorId = null;
                state.LookBackScanned = 0;
                state.LookBackOpened = 0;
                state.NextRunAt = now;
            }

            // Same unit of work: the settings and their audit entry commit together or not at all.
            Audit.Record(db, principal, id, "detection.settings_updated", "detection_settings", id, new { changes });
            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
            {
                return Results.Problem("The detection settings were changed at the same time by another request. Reload and try again.",
                    statusCode: StatusCodes.Status409Conflict);
            }
            return Results.Ok(new DetectionOverviewDto(ToDto(current), ToDto(state)));
        })
        .RequireRateLimiting("actions")
        .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(MaxBodyBytes));
    }

    /// <summary>Reads the body, or returns null when it is larger than <see cref="MaxBodyBytes"/>.</summary>
    private static async Task<byte[]?> ReadBodyAsync(HttpRequest http, CancellationToken ct)
    {
        if (http.ContentLength > MaxBodyBytes) return null;
        try
        {
            using var buffer = new MemoryStream();
            var chunk = new byte[1024];
            int read;
            while ((read = await http.Body.ReadAsync(chunk, ct)) > 0)
            {
                if (buffer.Length + read > MaxBodyBytes) return null;
                buffer.Write(chunk, 0, read);
            }
            return buffer.ToArray();
        }
        catch (BadHttpRequestException ex) when (ex.StatusCode == StatusCodes.Status413PayloadTooLarge)
        {
            return null;
        }
    }

    /// <summary>
    /// Allow-list parse of the PUT body. Every field is required; unknown fields and values outside the allowed
    /// ranges are each reported under their own name.
    /// </summary>
    internal static (UpdateDetectionSettingsRequest? Request, Dictionary<string, string[]> Errors) Parse(byte[] body)
    {
        var errors = new Dictionary<string, string[]>();
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(body);
        }
        catch (JsonException)
        {
            return (null, new() { ["body"] = ["The body is not valid JSON for this endpoint."] });
        }
        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return (null, new() { ["body"] = ["The body must be a JSON object."] });
            foreach (var p in root.EnumerateObject().Where(p => !Allowed.Contains(p.Name)))
                errors[p.Name] = ["Unknown field."];

            bool enabled = false;
            if (!root.TryGetProperty("enabled", out var e) || e.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                errors["enabled"] = ["Enabled is required and must be true or false."];
            else enabled = e.GetBoolean();

            var level = LogSeverity.Error;
            if (!root.TryGetProperty("minimumLevel", out var l) || l.ValueKind != JsonValueKind.String || !Levels.TryGetValue(l.GetString()!, out level))
                errors["minimumLevel"] = ["Minimum level must be warn, error or fatal."];

            var threshold = Int(root, "threshold", MinThreshold, MaxThreshold, "Threshold", "records", errors);
            var window = Int(root, "windowMinutes", MinWindowMinutes, MaxWindowMinutes, "Window", "minutes", errors);
            var lookBack = Int(root, "lookBackHours", MinLookBackHours, MaxLookBackHours, "Look-back", "hours", errors);
            var cooldown = Int(root, "cooldownMinutes", MinCooldownMinutes, MaxCooldownMinutes, "Cooldown", "minutes", errors);

            return errors.Count > 0
                ? (null, errors)
                : (new UpdateDetectionSettingsRequest(enabled, level, threshold, window, lookBack, cooldown), errors);
        }
    }

    private static int Int(JsonElement root, string name, int min, int max, string label, string unit, Dictionary<string, string[]> errors)
    {
        if (root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var value) && value >= min && value <= max)
            return value;
        errors[name] = [$"{label} is required and must be a whole number from {min} to {max} {unit}."];
        return 0;
    }

    /// <summary>Old and new value of every field that differs, keyed by the request field name.</summary>
    internal static Dictionary<string, Dictionary<string, object>> Diff(DetectionSettings current, UpdateDetectionSettingsRequest next)
    {
        var changes = new Dictionary<string, Dictionary<string, object>>();
        void Add(string field, object before, object after)
        {
            if (!Equals(before, after)) changes[field] = new() { ["old"] = before, ["new"] = after };
        }
        Add("enabled", current.Enabled, next.Enabled);
        Add("minimumLevel", DetectionLevels.Name(current.MinimumLevel), DetectionLevels.Name(next.MinimumLevel));
        Add("threshold", current.Threshold, next.Threshold);
        Add("windowMinutes", current.WindowMinutes, next.WindowMinutes);
        Add("lookBackHours", current.LookBackHours, next.LookBackHours);
        Add("cooldownMinutes", current.CooldownMinutes, next.CooldownMinutes);
        return changes;
    }

    private static DetectionSettingsDto ToDto(DetectionSettings? s)
    {
        var v = s ?? new DetectionSettings(); // defaults: off, error, 10, 5, 24, 30
        return new DetectionSettingsDto(v.Enabled, DetectionLevels.Name(v.MinimumLevel), v.Threshold, v.WindowMinutes, v.LookBackHours,
            v.CooldownMinutes, s?.UpdatedAt, s?.UpdatedBy);
    }

    /// <summary>The stored status, or a "has not run yet" status (zeros and nulls) when the detector has no row.</summary>
    private static DetectorStatusDto ToDto(DetectorState? s) =>
        s is null
            ? new DetectorStatusDto(null, null, null, 0, 0, 0, 0, 0, 0, 0, 0, false, null, null,
                new LookBackStatusDto(LookBackState.NotStarted, false, null, null, 0, 0))
            : new DetectorStatusDto(s.LastRunAt, s.LastSuccessAt, s.NextRunAt,
                s.RecordsScannedLast, s.RecordsScannedTotal,
                s.IncidentsOpenedLast, s.IncidentsOpenedTotal,
                s.BurstsLinkedLast, s.BurstsLinkedTotal,
                s.BurstsLimitedLast, s.BurstsLimitedTotal,
                s.Pending, s.LastError, s.LastErrorAt,
                new LookBackStatusDto(s.LookBackState, s.LookBackDue, s.LookBackFrom, s.LookBackUntil, s.LookBackScanned, s.LookBackOpened));

    private static Task<ProjectRole?> RoleOf(HauntOpsDbContext db, Guid projectId, Guid userId, CancellationToken ct) =>
        db.ProjectMembers.Where(m => m.ProjectId == projectId && m.UserId == userId).Select(m => (ProjectRole?)m.Role).FirstOrDefaultAsync(ct);
}
