using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using HauntOps.Contracts.AlertWebhookSchema;
using HauntOps.Domain;
using HauntOps.Infrastructure.Persistence;
using HauntOps.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace HauntOps.Api.Ingestion;

/// <summary>
/// Generic alert webhook (contracts/alert-webhook.schema.json). Anonymous, so every request must carry a valid
/// HMAC-SHA256 signature over "timestamp.body" made with the project's signing secret, and a timestamp within five
/// minutes. Invalid signatures and unknown projects get the same 401, so the endpoint does not reveal which projects exist.
/// </summary>
public static class AlertWebhookEndpoints
{
    public const long MaxBodyBytes = 256 * 1024;
    private const int MaxStoredDescription = 20000;
    public static readonly TimeSpan MaxClockSkew = TimeSpan.FromMinutes(5);
    private static readonly HashSet<string> Allowed = ["title", "description", "severity", "service", "occurredAt", "source", "idempotencyKey", "labels"];
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static string Sign(string secret, string timestamp, byte[] body)
    {
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(secret));
        hmac.TransformBlock(Encoding.UTF8.GetBytes(timestamp + "."), 0, timestamp.Length + 1, null, 0);
        hmac.TransformFinalBlock(body, 0, body.Length);
        return "sha256=" + Convert.ToHexString(hmac.Hash!).ToLowerInvariant();
    }

    public static void MapAlertWebhookEndpoints(this WebApplication app)
    {
        app.MapPost("/api/v1/webhooks/alerts/{projectId:guid}", async (
                Guid projectId, HttpRequest http, HauntOpsDbContext db, SecretProtector protector, ILoggerFactory loggers, CancellationToken ct) =>
            {
                var unauthorized = Results.Problem("Missing or invalid signature.", statusCode: StatusCodes.Status401Unauthorized);
                using var buffer = new MemoryStream();
                await http.Body.CopyToAsync(buffer, ct);
                var body = buffer.ToArray();

                var timestamp = http.Headers["X-HauntOps-Timestamp"].ToString();
                var signature = http.Headers["X-HauntOps-Signature"].ToString();
                if (!long.TryParse(timestamp, NumberStyles.None, CultureInfo.InvariantCulture, out var unix) || signature.Length == 0)
                    return unauthorized;
                var sentAt = DateTimeOffset.FromUnixTimeSeconds(Math.Clamp(unix, 0, 253402300799));
                if ((DateTimeOffset.UtcNow - sentAt).Duration() > MaxClockSkew)
                    return Results.Problem("The timestamp is more than five minutes away from the server clock.", statusCode: StatusCodes.Status401Unauthorized);

                var stored = await db.WebhookSecrets.FirstOrDefaultAsync(w => w.ProjectId == projectId, ct);
                if (stored is null || !protector.IsConfigured) return unauthorized;
                string secret;
                try
                {
                    secret = protector.Unprotect(stored.Ciphertext, IngestionCredentials.WebhookAssociatedData(projectId));
                }
                catch (CryptographicException)
                {
                    loggers.CreateLogger("Webhooks").LogWarning("Webhook secret of project {ProjectId} cannot be decrypted with the current key.", projectId);
                    return unauthorized;
                }
                var expected = Encoding.ASCII.GetBytes(Sign(secret, timestamp, body));
                if (!CryptographicOperations.FixedTimeEquals(expected, Encoding.ASCII.GetBytes(signature))) return unauthorized;

                // Authenticated from here on.
                var (request, errors) = Parse(body);
                if (errors.Count > 0) return Results.ValidationProblem(errors);
                var project = await db.Projects.SingleAsync(p => p.Id == projectId, ct);
                var key = string.IsNullOrWhiteSpace(request!.IdempotencyKey) ? http.Headers["X-HauntOps-Delivery"].ToString() : request.IdempotencyKey.Trim();
                key = string.IsNullOrWhiteSpace(key) ? null : "webhook:" + key[..Math.Min(key.Length, 150)];
                if (key is not null && await db.Incidents.FirstOrDefaultAsync(i => i.ProjectId == projectId && i.IdempotencyKey == key, ct) is { } existing)
                    return Results.Ok(new { incidentId = existing.Id, duplicate = true });

                var serviceName = request.Service?.Trim();
                var service = string.IsNullOrEmpty(serviceName) ? null
                    : await db.ProjectServices.Where(s => s.ProjectId == projectId && (s.Name == serviceName || s.PreviousNames.Contains(serviceName)))
                        .OrderBy(s => s.Name == serviceName ? 0 : 1).FirstOrDefaultAsync(ct);
                var description = request.Description?.Trim() ?? "";
                if (serviceName is { Length: > 0 } && service is null) description += $"\n\nReported service (not registered in the project): {serviceName}";
                if (request.Labels is { Count: > 0 })
                    description += "\n\nLabels:\n" + string.Join("\n", request.Labels.OrderBy(l => l.Key, StringComparer.Ordinal).Select(l => $"- {l.Key}: {l.Value}"));
                // The stored description holds the alert text plus service and labels; it must fit the incident column.
                if (description.Trim().Length > MaxStoredDescription)
                    return Results.ValidationProblem(new Dictionary<string, string[]>
                    {
                        ["description"] = [$"Description, service and labels together must be {MaxStoredDescription} characters or fewer."]
                    });

                var now = DateTimeOffset.UtcNow;
                stored.LastUsedAt = now;
                var incident = new Incident
                {
                    Id = Guid.NewGuid(), ProjectId = projectId, ServiceId = service?.Id, Title = Incidents.IncidentTitle.Clean(request.Title),
                    Description = description.Trim().Length == 0 ? "(no description in the alert)" : description.Trim(),
                    Severity = (IncidentSeverity)(int)request.Severity, Status = IncidentStatus.Open,
                    Source = string.IsNullOrWhiteSpace(request.Source) ? "webhook" : $"webhook:{request.Source.Trim()}",
                    Origin = project.Origin == DataOrigin.Demo ? DataOrigin.Demo : DataOrigin.Live,
                    OccurredAt = request.OccurredAt, CreatedAt = now, IdempotencyKey = key
                };
                db.Incidents.Add(incident);
                try
                {
                    await db.SaveChangesAsync(ct);
                }
                catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation } && key is not null)
                {
                    db.ChangeTracker.Clear();
                    var winner = await db.Incidents.FirstAsync(i => i.ProjectId == projectId && i.IdempotencyKey == key, ct);
                    return Results.Ok(new { incidentId = winner.Id, duplicate = true });
                }
                return Results.Created($"/api/v1/incidents/{incident.Id}", new { incidentId = incident.Id, duplicate = false });
            })
            .AllowAnonymous()
            .RequireRateLimiting("webhook")
            .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(MaxBodyBytes));
    }

    private static (AlertWebhookRequest? Request, Dictionary<string, string[]> Errors) Parse(byte[] body)
    {
        var errors = new Dictionary<string, string[]>();
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return (null, new() { ["body"] = ["The body must be a JSON object."] });
            foreach (var p in doc.RootElement.EnumerateObject().Where(p => !Allowed.Contains(p.Name)))
                errors[p.Name] = ["Unknown field."];
            if (!doc.RootElement.TryGetProperty("title", out var title) || title.ValueKind != JsonValueKind.String || Incidents.IncidentTitle.Clean(title.GetString()).Length is 0 or > 300)
                errors["title"] = ["Title is required (1 to 300 characters)."];
            if (!doc.RootElement.TryGetProperty("severity", out var severity) || severity.ValueKind != JsonValueKind.String ||
                severity.GetString() is not ("Low" or "Medium" or "High" or "Critical"))
                errors["severity"] = ["Severity must be Low, Medium, High or Critical."];
            if (errors.Count > 0) return (null, errors);
            var request = JsonSerializer.Deserialize<AlertWebhookRequest>(body, Json)!;
            if (request.Description is { Length: > 20000 }) errors["description"] = ["Description must be 20000 characters or fewer."];
            if (request.Service is { Length: > 200 }) errors["service"] = ["Service must be 200 characters or fewer."];
            if (request.Source is { Length: > 40 }) errors["source"] = ["Source must be 40 characters or fewer."];
            if (request.IdempotencyKey is { Length: > 150 }) errors["idempotencyKey"] = ["Idempotency key must be 150 characters or fewer."];
            if (request.Labels is { Count: > 30 } || request.Labels?.Any(l => l.Key.Length > 100 || (l.Value?.Length ?? 0) > 500) == true)
                errors["labels"] = ["At most 30 labels; keys up to 100 and values up to 500 characters."];
            if (request.OccurredAt is { } at && (at > DateTimeOffset.UtcNow.AddDays(1) || at < DateTimeOffset.UtcNow.AddYears(-10)))
                errors["occurredAt"] = ["occurredAt must be within the last 10 years and not in the future."];
            return (request, errors);
        }
        catch (JsonException)
        {
            return (null, new() { ["body"] = ["The body is not valid JSON for this endpoint."] });
        }
    }
}
