using System.Security.Claims;
using System.Text;
using System.Text.Json;
using HauntOps.Api.Auth;
using HauntOps.Api.Incidents;
using HauntOps.Domain;
using HauntOps.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace HauntOps.Api.Exports;

public record IncidentExportRow(Guid Id, string Project, string Title, string Description, IncidentSeverity Severity, IncidentStatus Status,
    string? Service, string Source, string? Assignee, DataOrigin Origin, DateTimeOffset? OccurredAt, DateTimeOffset CreatedAt,
    DateTimeOffset? ResolvedAt);

public record AuditExportRow(long Id, DateTimeOffset CreatedAt, string? ActorEmail, string Action, string TargetType, string? TargetId,
    JsonElement Details);

/// <summary>
/// CSV and JSON downloads of incidents (with the list's filters) and of audit trails, newest first, at most
/// Exports:MaxRows rows (default 10 000). A cut export says so in X-Export-Truncated and in the JSON.
/// </summary>
public static class ExportEndpoints
{
    public const int DefaultMaxRows = 10_000;
    private static readonly string[] IncidentHeader =
        ["id", "project", "title", "description", "severity", "status", "service", "source", "assignee", "origin", "occurredAt", "createdAt", "resolvedAt"];
    private static readonly string[] AuditHeader = ["id", "createdAt", "actorEmail", "action", "targetType", "targetId", "details"];

    public static void MapExportEndpoints(this WebApplication app)
    {
        app.MapGet("/api/v1/incidents/export", async (string? format, [AsParameters] IncidentEndpoints.IncidentFilters f, ClaimsPrincipal principal,
            HauntOpsDbContext db, HttpContext http, CancellationToken ct) =>
        {
            if (FormatProblem(format) is { } bad) return bad;
            var (query, problem) = IncidentEndpoints.Filter(db, principal.GetUserId(), f);
            if (problem is not null) return problem;
            var max = MaxRows(app);
            var ordered = query!.AsNoTracking().OrderByDescending(i => i.CreatedAt).ThenBy(i => i.Id);
            var truncated = await ordered.Take(max + 1).CountAsync(ct) > max;
            var rows = IncidentEndpoints.WithNames(db, ordered.Take(max)).AsNoTracking()
                .Select(r => new IncidentExportRow(r.Incident.Id, r.ProjectName, r.Incident.Title, r.Incident.Description, r.Incident.Severity,
                    r.Incident.Status, r.ServiceName, r.Incident.Source, r.AssigneeName, r.Incident.Origin, r.Incident.OccurredAt,
                    r.Incident.CreatedAt, r.Incident.ResolvedAt))
                .AsAsyncEnumerable();
            return Respond(http, format!, "incidents", truncated, rows, IncidentHeader, i => [i.Id, i.Project, i.Title, i.Description,
                i.Severity, i.Status, i.Service, i.Source, i.Assignee, i.Origin, i.OccurredAt, i.CreatedAt, i.ResolvedAt]);
        }).RequireAuthorization().RequireRateLimiting("exports");

        app.MapGet("/api/v1/projects/{id:guid}/audit/export", async (Guid id, string? format, DateTimeOffset? from, DateTimeOffset? to,
            ClaimsPrincipal principal, HauntOpsDbContext db, HttpContext http, CancellationToken ct) =>
        {
            if (FormatProblem(format) is { } bad) return bad;
            var userId = principal.GetUserId();
            var role = await db.ProjectMembers.Where(m => m.ProjectId == id && m.UserId == userId).Select(m => (ProjectRole?)m.Role).FirstOrDefaultAsync(ct);
            if (role is null) return Results.NotFound();
            if (role != ProjectRole.Owner) return Results.Problem("Only project owners can read the audit trail.", statusCode: StatusCodes.Status403Forbidden);
            return await AuditAsync(app, http, db.AuditEvents.Where(a => a.ProjectId == id), format!, from, to, $"project-audit-{id:N}", ct);
        }).RequireAuthorization().RequireRateLimiting("exports");

        // The same events as GET /api/v1/admin/audit: installation events and those of deleted projects.
        app.MapGet("/api/v1/admin/audit/export", async (string? format, DateTimeOffset? from, DateTimeOffset? to, HauntOpsDbContext db,
            HttpContext http, CancellationToken ct) =>
        {
            if (FormatProblem(format) is { } bad) return bad;
            var scope = db.AuditEvents.Where(a => a.ProjectId == null || !db.Projects.Any(p => p.Id == a.ProjectId));
            return await AuditAsync(app, http, scope, format!, from, to, "installation-audit", ct);
        }).RequireAdmin().RequireRateLimiting("exports");
    }

    private static async Task<IResult> AuditAsync(WebApplication app, HttpContext http, IQueryable<AuditEvent> scope,
        string format, DateTimeOffset? from, DateTimeOffset? to, string name, CancellationToken ct)
    {
        if (from is not null && to is not null && from > to)
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["from"] = ["The start of the date range is after its end."] });
        if (from is { } f) scope = scope.Where(a => a.CreatedAt >= f);
        if (to is { } t) scope = scope.Where(a => a.CreatedAt <= t);
        var max = MaxRows(app);
        var ordered = scope.AsNoTracking().OrderByDescending(a => a.Id);
        var truncated = await ordered.Take(max + 1).CountAsync(ct) > max;
        var rows = Rows(ordered.Take(max).AsAsyncEnumerable(), ct);
        return Respond(http, format, name, truncated, rows, AuditHeader,
            a => [a.Id, a.CreatedAt, a.ActorEmail, a.Action, a.TargetType, a.TargetId, a.Details.GetRawText()]);
    }

    private static int MaxRows(WebApplication app) => Math.Max(1, app.Configuration.GetValue("Exports:MaxRows", DefaultMaxRows));

    private static IResult? FormatProblem(string? format) => format is "csv" or "json" ? null
        : Results.ValidationProblem(new Dictionary<string, string[]> { ["format"] = ["Format must be csv or json."] });

    private static async IAsyncEnumerable<AuditExportRow> Rows(IAsyncEnumerable<AuditEvent> events,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        await foreach (var a in events.WithCancellation(ct))
            yield return new AuditExportRow(a.Id, a.CreatedAt, a.ActorEmail, a.Action, a.TargetType, a.TargetId,
                JsonDocument.Parse(a.Details).RootElement.Clone());
    }

    /// <summary>Streams the rows into the response as they are read, so an export never sits in memory whole.</summary>
    private static IResult Respond<T>(HttpContext http, string format, string name, bool truncated, IAsyncEnumerable<T> rows, string[] header,
        Func<T, IReadOnlyList<object?>> cells)
    {
        if (truncated) http.Response.Headers["X-Export-Truncated"] = "true";
        var file = $"hauntops-{name}-{DateTimeOffset.UtcNow:yyyyMMdd-HHmmss}";
        var ct = http.RequestAborted;
        if (format == "csv")
            return Results.Stream(async body =>
            {
                await using var writer = new StreamWriter(body, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true), 64 * 1024);
                await writer.WriteAsync(CsvWriter.Line(header));
                await foreach (var row in rows.WithCancellation(ct)) await writer.WriteAsync(CsvWriter.Line(cells(row)));
            }, "text/csv; charset=utf-8", file + ".csv");

        var options = http.RequestServices.GetRequiredService<Microsoft.Extensions.Options.IOptions<Microsoft.AspNetCore.Http.Json.JsonOptions>>()
            .Value.SerializerOptions;
        return Results.Stream(async body =>
        {
            // The serializer flushes synchronously, which response streams refuse: write into a buffer and copy it out
            // asynchronously every few rows.
            var buffer = new System.Buffers.ArrayBufferWriter<byte>(64 * 1024);
            await using var json = new Utf8JsonWriter(buffer);
            async Task DrainAsync()
            {
                await json.FlushAsync(ct);
                await body.WriteAsync(buffer.WrittenMemory, ct);
                buffer.ResetWrittenCount();
            }
            json.WriteStartObject();
            json.WriteString(options.PropertyNamingPolicy?.ConvertName("ExportedAt") ?? "exportedAt", DateTimeOffset.UtcNow);
            json.WriteBoolean(options.PropertyNamingPolicy?.ConvertName("Truncated") ?? "truncated", truncated);
            json.WriteStartArray(options.PropertyNamingPolicy?.ConvertName("Items") ?? "items");
            var n = 0;
            await foreach (var row in rows.WithCancellation(ct))
            {
                JsonSerializer.Serialize(json, row, options);
                if (++n % 200 == 0) await DrainAsync();
            }
            json.WriteEndArray();
            json.WriteEndObject();
            await DrainAsync();
        }, "application/json; charset=utf-8", file + ".json");
    }
}
