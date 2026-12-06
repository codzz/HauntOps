using System.Security.Claims;
using System.Text.Json;
using HauntOps.Api.Auth;
using HauntOps.Api.Ingestion;
using HauntOps.Contracts.LogIngestRequestSchema;
using HauntOps.Domain;
using HauntOps.Infrastructure.Persistence;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Npgsql;

namespace HauntOps.Api.Logs;

public static class LogEndpoints
{
    // About 1000 records of a few hundred bytes each, with headroom. Bigger batches must be split.
    public const long MaxBodyBytes = 2 * 1024 * 1024;
    // OTLP exporters batch by count, not size; allow larger bodies and split them into stored batches.
    public const long MaxOtlpBodyBytes = 8 * 1024 * 1024;

    public static void MapLogEndpoints(this WebApplication app)
    {
        app.MapPost("/api/v1/projects/{id:guid}/logs", async (
                Guid id, HttpRequest http, IOptions<JsonOptions> json, ClaimsPrincipal principal, HauntOpsDbContext db, CancellationToken ct) =>
            {
                var (project, denied) = await AuthorizeAsync(db, http, principal, id, ct);
                if (project is null) return denied!;

                // Parsed here rather than by parameter binding, so malformed JSON or an unknown level is a
                // 400 that names the failing path instead of an unhandled error.
                LogIngestRequest? request;
                try
                {
                    request = await JsonSerializer.DeserializeAsync<LogIngestRequest>(http.Body, json.Value.SerializerOptions, ct);
                }
                catch (JsonException ex)
                {
                    return Results.ValidationProblem(new Dictionary<string, string[]>
                    {
                        [ex.Path ?? "body"] = ["The body is not valid for this endpoint. Check the JSON syntax and that level is one of trace, debug, info, warn, error, fatal."]
                    });
                }

                var errors = LogIngestion.Validate(request, DateTimeOffset.UtcNow);
                if (errors.Count > 0) return Results.ValidationProblem(errors);
                return await StoreAsync(db, project, [request!], ct);
            })
            .AllowAnonymous() // authorised in the handler: a signed-in project member or a project token
            .RequireRateLimiting("ingest")
            .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(MaxBodyBytes));

        // OpenTelemetry logs over OTLP/HTTP with JSON encoding (an exporter's logs endpoint).
        app.MapPost("/api/v1/projects/{id:guid}/otlp/v1/logs", async (
                Guid id, HttpRequest http, ClaimsPrincipal principal, HauntOpsDbContext db, CancellationToken ct) =>
            {
                var (project, denied) = await AuthorizeAsync(db, http, principal, id, ct);
                if (project is null) return denied!;
                if (!(http.ContentType ?? "").StartsWith("application/json", StringComparison.OrdinalIgnoreCase))
                    return Results.Problem("Only the OTLP/HTTP JSON encoding is supported. Configure the exporter with protocol http/json.",
                        statusCode: StatusCodes.Status415UnsupportedMediaType);

                List<LogIngestRequest> batches;
                try
                {
                    using var doc = await JsonDocument.ParseAsync(http.Body, cancellationToken: ct);
                    batches = OtlpLogs.ToBatches(doc.RootElement);
                }
                catch (JsonException)
                {
                    return Results.ValidationProblem(new Dictionary<string, string[]> { ["body"] = ["The body is not valid JSON."] });
                }
                catch (OtlpLogs.InvalidOtlp ex)
                {
                    return Results.ValidationProblem(new Dictionary<string, string[]> { [ex.Path] = [ex.Message] });
                }
                var now = DateTimeOffset.UtcNow;
                // A record with an impossible timestamp is rejected on its own (OTLP partial success) instead of the
                // whole export: the Collector treats a 400 as permanent and would drop every other record with it.
                var (kept, rejected) = OtlpLogs.WithoutOutOfRange(batches, now);
                var partial = rejected == 0 ? null : new
                {
                    rejectedLogRecords = rejected,
                    errorMessage = $"{rejected} record(s) had a timestamp more than a day in the future or more than 10 years old and were not stored."
                };
                if (kept.Count == 0) return Results.Ok(partial is null ? new { } : new { partialSuccess = partial }); // an empty export is valid

                foreach (var batch in kept)
                {
                    var errors = LogIngestion.Validate(batch, now);
                    if (errors.Count > 0) return Results.ValidationProblem(errors);
                }
                var stored = await StoreAsync(db, project, kept, ct);
                if (stored is not IStatusCodeHttpResult { StatusCode: 200 }) return stored;
                // ExportLogsServiceResponse: an empty object means every record was accepted.
                return Results.Ok(partial is null ? new { } : new { partialSuccess = partial });
            })
            .AllowAnonymous()
            .RequireRateLimiting("ingest")
            .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(MaxOtlpBodyBytes));
    }

    /// <summary>
    /// A project token sent as "Authorization: Bearer hops_..." for this project, or a signed-in member of the project.
    /// Without either: 401. A signed-in user who is not a member: 404, so other projects are not revealed.
    /// </summary>
    private static async Task<(Project? Project, IResult? Denied)> AuthorizeAsync(
        HauntOpsDbContext db, HttpRequest http, ClaimsPrincipal principal, Guid projectId, CancellationToken ct)
    {
        if (IngestionCredentials.HasBearerToken(http))
        {
            var token = await IngestionCredentials.FindTokenAsync(db, http, projectId, ct);
            if (token is null)
                return (null, Results.Problem("The token is not valid for this project, or it was revoked.", statusCode: StatusCodes.Status401Unauthorized));
            return (await db.Projects.SingleAsync(p => p.Id == projectId, ct), null);
        }
        if (principal.Identity?.IsAuthenticated != true)
            return (null, Results.Problem("Sign in, or send a project token as Authorization: Bearer hops_...", statusCode: StatusCodes.Status401Unauthorized));
        var project = await db.AccessibleProjects(principal.GetUserId()).FirstOrDefaultAsync(p => p.Id == projectId, ct);
        return project is null ? (null, Results.NotFound()) : (project, null);
    }

    private static async Task<IResult> StoreAsync(HauntOpsDbContext db, Project project, List<LogIngestRequest> batches, CancellationToken ct)
    {
        // Records sent to a demo project are demo data too, so they are labelled the same way.
        var origin = project.Origin == DataOrigin.Demo ? DataOrigin.Demo : DataOrigin.Live;
        int accepted = 0, duplicates = 0;
        try
        {
            foreach (var batch in batches)
            {
                var result = await LogIngestion.StoreAsync(db, project.Id, batch, origin, ct);
                accepted += result.Accepted;
                duplicates += result.Duplicates;
            }
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            return Results.Problem("The same records were being ingested concurrently. Retry the request; stored records are skipped.",
                statusCode: StatusCodes.Status409Conflict);
        }
        return Results.Ok(new LogIngestResult(accepted, duplicates));
    }
}
