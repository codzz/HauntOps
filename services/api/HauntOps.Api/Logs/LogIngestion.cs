using System.Text.Json;
using System.Text.RegularExpressions;
using HauntOps.Contracts.LogIngestRequestSchema;
using HauntOps.Domain;
using HauntOps.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace HauntOps.Api.Logs;

public record LogIngestResult(int Accepted, int Duplicates);

/// <summary>
/// Validates and stores structured log records (contracts/log-ingest-request.schema.json). Used by the
/// ingestion endpoint and by the demo seeder, so demo logs go through exactly the same checks.
/// Records are stored as received; redaction happens when evidence or prompts are built from them.
/// </summary>
public static partial class LogIngestion
{
    public const int MaxRecordsPerRequest = 1000;
    public const int MaxMessageLength = 8000;
    private const int MaxAttributesJsonLength = 8000;
    private const int MaxReportedErrors = 20;

    [GeneratedRegex("^[A-Za-z0-9._:/-]+$")]
    private static partial Regex SourcePattern();

    public static Dictionary<string, string[]> Validate(LogIngestRequest? request, DateTimeOffset now)
    {
        var errors = new Dictionary<string, string[]>();
        void Add(string key, string message)
        {
            if (errors.Count < MaxReportedErrors) errors[key] = [message];
        }

        if (request is null)
        {
            Add("body", "A JSON body with source and records is required.");
            return errors;
        }
        if (string.IsNullOrWhiteSpace(request.Source) || request.Source.Length > 100 || !SourcePattern().IsMatch(request.Source))
            Add("source", "Source is required: 1-100 characters of letters, digits and . _ : / -");
        if (request.Records is null || request.Records.Count == 0)
        {
            Add("records", "At least one record is required.");
            return errors;
        }
        if (request.Records.Count > MaxRecordsPerRequest)
        {
            Add("records", $"At most {MaxRecordsPerRequest} records are accepted per request.");
            return errors;
        }

        for (var i = 0; i < request.Records.Count; i++)
        {
            var r = request.Records[i];
            var key = $"records[{i}]";
            if (r is null) { Add(key, "Record must be an object."); continue; }
            if (r.Timestamp == default || r.Timestamp < now.AddYears(-10) || r.Timestamp > now.AddDays(1))
                Add($"{key}.timestamp", "Timestamp is required and must be within the last 10 years and not in the future.");
            if (!Enum.IsDefined(r.Level))
                Add($"{key}.level", "Level must be one of trace, debug, info, warn, error, fatal.");
            if (string.IsNullOrWhiteSpace(r.Service) || r.Service.Length > 200)
                Add($"{key}.service", "Service is required, at most 200 characters.");
            if (string.IsNullOrWhiteSpace(r.Message))
                Add($"{key}.message", "Message is required.");
            if (r.RecordId is { Length: > 200 }) Add($"{key}.recordId", "RecordId must be at most 200 characters.");
            if (r.RequestId is { Length: > 200 }) Add($"{key}.requestId", "RequestId must be at most 200 characters.");
            if (r.TraceId is { Length: > 200 }) Add($"{key}.traceId", "TraceId must be at most 200 characters.");
            if (r.Attributes is not null)
            {
                if (r.Attributes is not JsonElement { ValueKind: JsonValueKind.Object or JsonValueKind.Null } element)
                    Add($"{key}.attributes", "Attributes must be a JSON object.");
                else if (element.ValueKind == JsonValueKind.Object &&
                         (element.EnumerateObject().Count() > 50 || element.GetRawText().Length > MaxAttributesJsonLength))
                    Add($"{key}.attributes", $"Attributes may have at most 50 properties and {MaxAttributesJsonLength} characters.");
            }
        }
        return errors;
    }

    /// <summary>Stores a validated request. Records whose recordId is already stored for this project and source are skipped.</summary>
    public static async Task<LogIngestResult> StoreAsync(
        HauntOpsDbContext db, Guid projectId, LogIngestRequest request, DataOrigin origin, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        var incomingIds = request.Records.Where(r => r.RecordId is not null).Select(r => r.RecordId!).Distinct().ToList();
        var existing = incomingIds.Count == 0
            ? []
            : (await db.LogRecords
                .Where(l => l.ProjectId == projectId && l.Source == request.Source && incomingIds.Contains(l.SourceRecordId!))
                .Select(l => l.SourceRecordId!)
                .ToListAsync(ct)).ToHashSet();

        var seen = new HashSet<string>(existing);
        var accepted = 0;
        var duplicates = 0;
        foreach (var r in request.Records)
        {
            if (r.RecordId is not null && !seen.Add(r.RecordId))
            {
                duplicates++;
                continue;
            }
            db.LogRecords.Add(new LogRecord
            {
                Id = Guid.NewGuid(),
                ProjectId = projectId,
                Source = request.Source,
                SourceRecordId = r.RecordId,
                LoggedAt = r.Timestamp.ToUniversalTime(),
                Level = ToSeverity(r.Level),
                Service = r.Service.Trim(),
                // Long messages (stack traces) are cut instead of refusing the whole batch, as the OTLP endpoint does.
                Message = r.Message.Length > MaxMessageLength ? r.Message[..MaxMessageLength] : r.Message,
                RequestId = string.IsNullOrWhiteSpace(r.RequestId) ? null : r.RequestId,
                TraceId = string.IsNullOrWhiteSpace(r.TraceId) ? null : r.TraceId,
                Attributes = r.Attributes is JsonElement { ValueKind: JsonValueKind.Object } a ? a.GetRawText() : "{}",
                Origin = origin,
                IngestedAt = now
            });
            accepted++;
        }
        await db.SaveChangesAsync(ct);
        return new LogIngestResult(accepted, duplicates);
    }

    private static LogSeverity ToSeverity(LogRecordInputLevel level) => level switch
    {
        LogRecordInputLevel.Trace => LogSeverity.Trace,
        LogRecordInputLevel.Debug => LogSeverity.Debug,
        LogRecordInputLevel.Info => LogSeverity.Info,
        LogRecordInputLevel.Warn => LogSeverity.Warn,
        LogRecordInputLevel.Error => LogSeverity.Error,
        LogRecordInputLevel.Fatal => LogSeverity.Fatal,
        _ => throw new ArgumentOutOfRangeException(nameof(level))
    };
}
