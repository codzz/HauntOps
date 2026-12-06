using System.Text.Json;
using HauntOps.Api.Investigations;
using HauntOps.Domain;
using HauntOps.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace HauntOps.Api.Ingestion;

/// <summary>Resolved: incidents closed because their alert stopped firing. Ignored: resolved alerts with nothing open to close.</summary>
public record AlertReceiptDto(int Created, int Duplicates, int Ignored, IReadOnlyList<Guid> IncidentIds, int Resolved = 0);

/// <summary>
/// Receivers for the senders' own webhook payloads (docs/specs/alert-receivers). Anonymous, so every request must
/// carry the project's alert token. A wrong token and an unknown project get the same 401. Firing alerts open
/// incidents; nothing is investigated or closed automatically.
/// </summary>
public static class AlertReceiverEndpoints
{
    private static readonly string[] Senders = ["alertmanager", "grafana"];

    public static void MapAlertReceiverEndpoints(this WebApplication app)
    {
        app.MapAlertTokenEndpoints();
        foreach (var sender in Senders)
            app.MapPost($"/api/v1/webhooks/alerts/{{projectId:guid}}/{sender}",
                    (Guid projectId, HttpRequest http, HauntOpsDbContext db, CancellationToken ct) => ReceiveAsync(sender, projectId, http, db, ct))
                .AllowAnonymous()
                .RequireRateLimiting("webhook")
                .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(AlertWebhookEndpoints.MaxBodyBytes));
    }

    private static async Task<IResult> ReceiveAsync(string sender, Guid projectId, HttpRequest http, HauntOpsDbContext db, CancellationToken ct)
    {
        var token = await FindTokenAsync(db, http, projectId, ct);
        if (token is null) return Results.Problem("Missing or invalid alert token.", statusCode: StatusCodes.Status401Unauthorized);

        using var buffer = new MemoryStream();
        await http.Body.CopyToAsync(buffer, ct);
        var (alerts, error) = AlertPayload.Parse(buffer.ToArray());
        if (alerts is null) return Results.ValidationProblem(new Dictionary<string, string[]> { ["body"] = [error!] });

        token.LastUsedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);

        var project = await db.Projects.AsNoTracking().SingleAsync(p => p.Id == projectId, ct);
        var services = await db.ProjectServices.AsNoTracking().Where(s => s.ProjectId == projectId).ToListAsync(ct);
        var created = new List<Guid>();
        var duplicates = 0;
        foreach (var alert in alerts.Where(a => a.Firing))
        {
            var incident = ToIncident(sender, project, services, alert);
            if (await ExistsAsync(db, projectId, incident.IdempotencyKey!, ct))
            {
                duplicates++;
                continue;
            }
            db.Incidents.Add(incident);
            // Saved one by one, so a concurrent delivery of one alert does not lose the others.
            try
            {
                await db.SaveChangesAsync(ct);
                created.Add(incident.Id);
            }
            catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
            {
                db.ChangeTracker.Clear();
                duplicates++;
            }
        }
        // A resolved alert closes the incident its firing opened, unless someone already resolved it.
        var resolved = 0;
        foreach (var alert in alerts.Where(a => !a.Firing))
        {
            var key = AlertPayload.IdempotencyKey(sender, alert);
            var incident = await db.Incidents.FirstOrDefaultAsync(i => i.ProjectId == projectId && i.IdempotencyKey == key && i.Status != IncidentStatus.Resolved, ct);
            if (incident is null) continue;
            var now = DateTimeOffset.UtcNow;
            incident.Status = IncidentStatus.Resolved;
            incident.ResolvedAt = now;
            incident.ResolutionNote = $"Resolved automatically: {SenderName(sender)} reported that the alert stopped firing.";
            var evt = new IncidentEvent
            {
                Id = Guid.NewGuid(), ProjectId = projectId, IncidentId = incident.Id, InvestigationId = null, Type = "incident.resolved",
                Payload = JsonSerializer.Serialize(new { resolvedBy = (Guid?)null, source = $"webhook:{sender}", note = incident.ResolutionNote }),
                Origin = incident.Origin, CreatedAt = now
            };
            db.IncidentEvents.Add(evt);
            db.OutboxMessages.Add(OutboxMessages.ForEvent(evt, now));
            await db.SaveChangesAsync(ct);
            resolved++;
        }
        return Results.Ok(new AlertReceiptDto(created.Count, duplicates, alerts.Count(a => !a.Firing) - resolved, created, resolved));
    }

    private static string SenderName(string sender) => sender == "grafana" ? "Grafana" : "Alertmanager";

    private static async Task<AlertToken?> FindTokenAsync(HauntOpsDbContext db, HttpRequest http, Guid projectId, CancellationToken ct)
    {
        var header = http.Headers.Authorization.ToString();
        if (!header.StartsWith("Bearer " + AlertTokenEndpoints.Prefix, StringComparison.Ordinal)) return null;
        var hash = IngestionCredentials.Hash(header["Bearer ".Length..].Trim());
        return await db.AlertTokens.FirstOrDefaultAsync(t => t.ProjectId == projectId && t.TokenHash == hash, ct);
    }

    private static Task<bool> ExistsAsync(HauntOpsDbContext db, Guid projectId, string key, CancellationToken ct) =>
        db.Incidents.AnyAsync(i => i.ProjectId == projectId && i.IdempotencyKey == key, ct);

    private static Incident ToIncident(string sender, Project project, List<ProjectService> services, SenderAlert alert)
    {
        var serviceName = AlertPayload.ServiceName(alert);
        var service = services.FirstOrDefault(s => s.Name == serviceName) ?? services.FirstOrDefault(s => s.Answers(serviceName));
        return new Incident
        {
            Id = Guid.NewGuid(), ProjectId = project.Id, ServiceId = service?.Id,
            Title = AlertPayload.Title(alert),
            Description = AlertPayload.Description(alert, service is null ? serviceName : null),
            Severity = AlertPayload.Severity(alert), Status = IncidentStatus.Open, Source = $"webhook:{sender}",
            Origin = project.Origin == DataOrigin.Demo ? DataOrigin.Demo : DataOrigin.Live,
            OccurredAt = AlertPayload.OccurredAt(alert), CreatedAt = DateTimeOffset.UtcNow,
            IdempotencyKey = AlertPayload.IdempotencyKey(sender, alert)
        };
    }
}
