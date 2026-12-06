using System.Security.Claims;
using System.Text.Json;
using HauntOps.Api.Approvals;
using HauntOps.Api.Auth;
using HauntOps.Domain;
using HauntOps.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace HauntOps.Api.Projects;

public record DiscoveryDto(
    Guid Id, Guid ProjectId, DiscoveryStatus Status, int Attempts, string? CommitSha, JsonElement? Result, string? Error,
    DateTimeOffset CreatedAt, DateTimeOffset? StartedAt, DateTimeOffset? CompletedAt);

/// <summary>Project discovery: queued here, processed by the worker, read back by the project page.</summary>
public static class DiscoveryEndpoints
{
    public static void MapDiscoveryEndpoints(this WebApplication app)
    {
        app.MapPost("/api/v1/projects/{id:guid}/discover", async (Guid id, ClaimsPrincipal principal, HauntOpsDbContext db, CancellationToken ct) =>
        {
            var userId = principal.GetUserId();
            var project = await db.AccessibleProjects(userId).FirstOrDefaultAsync(p => p.Id == id, ct);
            if (project is null) return Results.NotFound();
            if (project.RepositoryKind is RepositoryKind.None)
                return Results.Problem("This project has no repository connected, so there is nothing to discover.", statusCode: StatusCodes.Status409Conflict);

            var active = await db.ProjectDiscoveryRecords
                .Where(d => d.ProjectId == id && (d.Status == DiscoveryStatus.Queued || d.Status == DiscoveryStatus.Running))
                .FirstOrDefaultAsync(ct);
            if (active is not null) return Results.Ok(ToDto(active));

            var record = new ProjectDiscoveryRecord
            {
                Id = Guid.NewGuid(), ProjectId = id, Status = DiscoveryStatus.Queued, RequestedBy = userId, CreatedAt = DateTimeOffset.UtcNow
            };
            db.ProjectDiscoveryRecords.Add(record);
            Audit.Record(db, principal, id, "discovery.started", "project", id);
            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
            {
                db.ChangeTracker.Clear();
                var winner = await db.ProjectDiscoveryRecords
                    .FirstAsync(d => d.ProjectId == id && (d.Status == DiscoveryStatus.Queued || d.Status == DiscoveryStatus.Running), ct);
                return Results.Ok(ToDto(winner));
            }
            return Results.Accepted($"/api/v1/projects/{id}/discovery", ToDto(record));
        }).RequireAuthorization().RequireRateLimiting("actions");

        app.MapGet("/api/v1/projects/{id:guid}/discovery", async (Guid id, ClaimsPrincipal principal, HauntOpsDbContext db, CancellationToken ct) =>
        {
            if (!await db.AccessibleProjects(principal.GetUserId()).AnyAsync(p => p.Id == id, ct)) return Results.NotFound();
            var latest = await db.ProjectDiscoveryRecords.Where(d => d.ProjectId == id).OrderByDescending(d => d.CreatedAt).FirstOrDefaultAsync(ct);
            // 204 when discovery never ran, so "not run yet" is not confused with "not allowed" (404).
            return latest is null ? Results.NoContent() : Results.Ok(ToDto(latest));
        }).RequireAuthorization();
    }

    public static DiscoveryDto ToDto(ProjectDiscoveryRecord d) => new(
        d.Id, d.ProjectId, d.Status, d.Attempts, d.CommitSha,
        d.Result is null ? null : JsonDocument.Parse(d.Result).RootElement.Clone(),
        d.Error, d.CreatedAt, d.StartedAt, d.CompletedAt);
}
