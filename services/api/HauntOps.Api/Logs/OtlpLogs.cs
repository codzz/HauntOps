using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using HauntOps.Contracts.LogIngestRequestSchema;

namespace HauntOps.Api.Logs;

/// <summary>
/// Maps an OTLP ExportLogsServiceRequest (JSON encoding) to log ingestion batches, so OTLP records go through the
/// same validation and storage as structured logs.
///
/// - service: resource attribute service.name (required by the OTLP semantic conventions; "unknown_service" otherwise).
/// - level: severityNumber ranges (1-4 trace ... 21-24 fatal), else severityText, else info.
/// - message: body.stringValue, or the JSON of a structured body.
/// - timestamp: timeUnixNano, else observedTimeUnixNano.
/// - traceId from the record; requestId from the attribute http.request_id, request.id or request_id.
/// - recordId: a hash of the record's content, so an exporter retrying the same batch does not store it twice.
/// </summary>
public static class OtlpLogs
{
    public sealed class InvalidOtlp(string path, string message) : Exception(message)
    {
        public string Path { get; } = path;
    }

    private const string Source = "otlp";
    private static readonly string[] RequestIdKeys = ["http.request_id", "request.id", "request_id"];

    public static List<LogIngestRequest> ToBatches(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object) throw new InvalidOtlp("body", "The body must be an ExportLogsServiceRequest object.");
        var records = new List<LogRecordInput>();
        if (!root.TryGetProperty("resourceLogs", out var resourceLogs)) return [];
        if (resourceLogs.ValueKind != JsonValueKind.Array) throw new InvalidOtlp("resourceLogs", "resourceLogs must be an array.");

        var r = 0;
        foreach (var resource in resourceLogs.EnumerateArray())
        {
            var resourceAttributes = resource.TryGetProperty("resource", out var res) ? Attributes(res) : [];
            var service = resourceAttributes.TryGetValue("service.name", out var name) && name is JsonValue v && v.TryGetValue(out string? s) && s.Length > 0
                ? s : "unknown_service";
            var l = 0;
            foreach (var scope in Array(resource, "scopeLogs"))
            {
                foreach (var log in Array(scope, "logRecords"))
                {
                    var path = $"resourceLogs[{r}].scopeLogs[{l}].logRecords[{records.Count}]";
                    records.Add(ToRecord(log, service, resourceAttributes, path));
                }
                l++;
            }
            r++;
        }
        return records.Chunk(LogIngestion.MaxRecordsPerRequest)
            .Select(chunk => new LogIngestRequest { Source = Source, Records = [.. chunk] }).ToList();
    }

    /// <summary>Drops records whose timestamps fail the ingestion rule (more than a day ahead or more than 10 years old).</summary>
    public static (List<LogIngestRequest> Kept, int Rejected) WithoutOutOfRange(List<LogIngestRequest> batches, DateTimeOffset now)
    {
        var rejected = 0;
        var kept = new List<LogIngestRequest>();
        foreach (var batch in batches)
        {
            var records = batch.Records.Where(r => r.Timestamp >= now.AddYears(-10) && r.Timestamp <= now.AddDays(1)).ToList();
            rejected += batch.Records.Count - records.Count;
            if (records.Count > 0) kept.Add(new LogIngestRequest { Source = batch.Source, Records = records });
        }
        return (kept, rejected);
    }

    private static LogRecordInput ToRecord(JsonElement log, string service, Dictionary<string, JsonNode?> resourceAttributes, string path)
    {
        var nanos = Nanos(log, "timeUnixNano") is > 0 and var t ? t : Nanos(log, "observedTimeUnixNano");
        if (nanos is not > 0) throw new InvalidOtlp($"{path}.timeUnixNano", "timeUnixNano or observedTimeUnixNano is required.");
        var timestamp = DateTimeOffset.UnixEpoch.AddTicks(nanos.Value / 100);

        var message = log.TryGetProperty("body", out var body) ? AnyValueText(body) : "";
        if (string.IsNullOrWhiteSpace(message)) message = "(empty log body)";
        var attributes = Attributes(log);
        var requestId = RequestIdKeys.Select(k => attributes.TryGetValue(k, out var n) ? n?.ToString() : null).FirstOrDefault(x => !string.IsNullOrEmpty(x));
        var traceId = log.TryGetProperty("traceId", out var tr) && tr.ValueKind == JsonValueKind.String && tr.GetString() is { Length: > 0 } id ? id : null;

        var extra = new JsonObject();
        foreach (var (k, value) in attributes.Take(40)) extra[k] = value?.DeepClone();
        foreach (var (k, value) in resourceAttributes.Where(a => a.Key != "service.name").Take(9)) extra["resource." + k] = value?.DeepClone();
        if (log.TryGetProperty("spanId", out var span) && span.ValueKind == JsonValueKind.String) extra["spanId"] = span.GetString();

        var level = Level(log);
        var fingerprint = $"{service}\n{nanos}\n{level}\n{message}\n{traceId}\n{extra.ToJsonString()}";
        return new LogRecordInput
        {
            RecordId = "otlp:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(fingerprint)))[..32].ToLowerInvariant(),
            Timestamp = timestamp,
            Level = level,
            Service = service.Length > 200 ? service[..200] : service,
            Message = message.Length > LogIngestion.MaxMessageLength ? message[..LogIngestion.MaxMessageLength] : message,
            RequestId = requestId is { Length: > 200 } ? requestId[..200] : requestId,
            TraceId = traceId is { Length: > 200 } ? traceId[..200] : traceId,
            Attributes = extra.Count == 0 ? null : JsonDocument.Parse(Truncate(extra)).RootElement.Clone()
        };
    }

    /// <summary>Keeps the serialized attributes within the ingestion limit by dropping the last entries.</summary>
    private static string Truncate(JsonObject attributes)
    {
        var json = attributes.ToJsonString();
        while (json.Length > 8000 && attributes.Count > 0)
        {
            attributes.Remove(attributes.Last().Key);
            json = attributes.ToJsonString();
        }
        return json;
    }

    private static LogRecordInputLevel Level(JsonElement log)
    {
        if (log.TryGetProperty("severityNumber", out var n) && n.TryGetInt32(out var number) && number is >= 1 and <= 24)
            return ((number - 1) / 4) switch
            {
                0 => LogRecordInputLevel.Trace, 1 => LogRecordInputLevel.Debug, 2 => LogRecordInputLevel.Info,
                3 => LogRecordInputLevel.Warn, 4 => LogRecordInputLevel.Error, _ => LogRecordInputLevel.Fatal
            };
        var text = log.TryGetProperty("severityText", out var s) && s.ValueKind == JsonValueKind.String ? s.GetString()!.Trim().ToLowerInvariant() : "";
        return text switch
        {
            "trace" => LogRecordInputLevel.Trace,
            "debug" => LogRecordInputLevel.Debug,
            "warn" or "warning" => LogRecordInputLevel.Warn,
            "error" or "err" => LogRecordInputLevel.Error,
            "fatal" or "critical" or "crit" => LogRecordInputLevel.Fatal,
            _ => LogRecordInputLevel.Info
        };
    }

    // OTLP JSON encodes 64-bit integers as strings, but some senders use numbers.
    private static long? Nanos(JsonElement e, string name)
    {
        if (!e.TryGetProperty(name, out var v)) return null;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n)) return n;
        if (v.ValueKind == JsonValueKind.String && long.TryParse(v.GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out var s)) return s;
        return null;
    }

    private static IEnumerable<JsonElement> Array(JsonElement e, string name) =>
        e.TryGetProperty(name, out var a) && a.ValueKind == JsonValueKind.Array ? a.EnumerateArray() : [];

    private static Dictionary<string, JsonNode?> Attributes(JsonElement e) => KeyValues(Array(e, "attributes"));

    private static Dictionary<string, JsonNode?> KeyValues(IEnumerable<JsonElement> pairs)
    {
        var result = new Dictionary<string, JsonNode?>(StringComparer.Ordinal);
        foreach (var kv in pairs.Take(100))
        {
            if (!kv.TryGetProperty("key", out var key) || key.ValueKind != JsonValueKind.String) continue;
            var k = key.GetString()!;
            if (k.Length is 0 or > 100) continue;
            result[k] = kv.TryGetProperty("value", out var value) ? AnyValue(value) : null;
        }
        return result;
    }

    /// <summary>OTLP AnyValue to plain JSON: strings, numbers and booleans as themselves, arrays and maps recursively.</summary>
    private static JsonNode? AnyValue(JsonElement v)
    {
        if (v.ValueKind != JsonValueKind.Object) return null;
        if (v.TryGetProperty("stringValue", out var s)) return s.GetString();
        if (v.TryGetProperty("boolValue", out var b) && b.ValueKind is JsonValueKind.True or JsonValueKind.False) return b.GetBoolean();
        if (v.TryGetProperty("intValue", out var i))
            return i.ValueKind == JsonValueKind.String && long.TryParse(i.GetString(), out var parsed) ? parsed : i.TryGetInt64(out var num) ? num : null;
        if (v.TryGetProperty("doubleValue", out var d) && d.TryGetDouble(out var dbl)) return dbl;
        if (v.TryGetProperty("arrayValue", out var arr))
            return new JsonArray(Array(arr, "values").Take(50).Select(AnyValue).ToArray());
        if (v.TryGetProperty("kvlistValue", out var kvl))
        {
            var obj = new JsonObject();
            foreach (var (k, value) in KeyValues(Array(kvl, "values"))) obj[k] = value;
            return obj;
        }
        if (v.TryGetProperty("bytesValue", out var bytes)) return bytes.GetString();
        return null;
    }

    private static string AnyValueText(JsonElement v) => AnyValue(v) switch
    {
        null => "",
        JsonValue value when value.TryGetValue(out string? text) => text,
        var node => node.ToJsonString()
    };
}
