using System.Security.Claims;
using System.Text.Json;
using HauntOps.Api.Auth;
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

    public static void MapLogEndpoints(this WebApplication app)
    {
        app.MapPost("/api/v1/projects/{id:guid}/logs", async (
                Guid id, HttpRequest http, IOptions<JsonOptions> json, ClaimsPrincipal principal, HauntOpsDbContext db, CancellationToken ct) =>
            {
                var userId = principal.GetUserId();
                var project = await db.AccessibleProjects(userId).FirstOrDefaultAsync(p => p.Id == id, ct);
                if (project is null) return Results.NotFound();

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

                try
                {
                    // Records sent to a demo project are demo data too, so they are labelled the same way.
                    var origin = project.Origin == DataOrigin.Demo ? DataOrigin.Demo : DataOrigin.Live;
                    var result = await LogIngestion.StoreAsync(db, project.Id, request!, origin, ct);
                    return Results.Ok(result);
                }
                catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
                {
                    return Results.Problem("The same records were being ingested concurrently. Retry the request; stored records are skipped.",
                        statusCode: StatusCodes.Status409Conflict);
                }
            })
            .RequireAuthorization()
            .RequireRateLimiting("ingest")
            .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(MaxBodyBytes));
    }
}
