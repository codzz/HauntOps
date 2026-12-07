using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using HauntOps.Domain;

namespace HauntOps.Api.Integrations;

/// <summary>
/// Settings of the log and metric sources (Prometheus, Grafana Loki, Elastic, Azure Monitor), checked when an owner saves
/// them and stored as the integration's config. Query templates may use {services}: the worker replaces it with the
/// investigated services, escaped for the query language.
/// </summary>
public static partial class ObservabilitySettings
{
    public const string AuthNone = "none";
    public const string AuthBearer = "bearer";
    public const string AuthBasic = "basic";
    public const string AuthApiKey = "apiKey";

    public const string DefaultLokiQuery = "{service_name=~\"{services}\"}";
    public const string DefaultElasticIndex = "logs-*";
    public const string DefaultAzureQuery =
        "AppTraces\n" +
        "| where array_length(dynamic([{services}])) == 0 or AppRoleName in (dynamic([{services}]))\n" +
        "| project timestamp = TimeGenerated, level = case(SeverityLevel >= 4, \"fatal\", SeverityLevel == 3, \"error\", " +
        "SeverityLevel == 2, \"warn\", \"info\"), service = AppRoleName, message = Message, requestId = OperationId";

    public const int MaxQueries = 10;

    public static bool IsObservability(IntegrationKind kind) =>
        kind is IntegrationKind.Prometheus or IntegrationKind.Loki or IntegrationKind.Elastic or IntegrationKind.AzureMonitor;

    /// <summary>The authentication a saved config uses. Azure Monitor always signs in with its client secret.</summary>
    public static string AuthOf(IntegrationKind kind, string config)
    {
        if (kind == IntegrationKind.AzureMonitor) return AuthBearer;
        if (DeploymentSettings.HostKind(kind) is not null) return AuthNone;
        using var doc = JsonDocument.Parse(config);
        return doc.RootElement.TryGetProperty("auth", out var a) && a.GetString() is { } auth ? auth : AuthNone;
    }

    /// <summary>
    /// Checks the settings of one source. Returns field errors, the config to store, and whether the source uses a
    /// credential at all (with auth "none" no credential may be sent and a stored one is deleted).
    /// </summary>
    public static (Dictionary<string, string[]> Errors, object Config, bool UsesSecret) Validate(
        IntegrationKind kind, JsonElement? settings, string? secret, bool hasStoredSecret)
    {
        var errors = new Dictionary<string, string[]>();
        var s = settings is { ValueKind: JsonValueKind.Object } value ? value : default;
        string? Text(string name) => s.ValueKind == JsonValueKind.Object && s.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String
            ? p.GetString()!.Trim() : null;

        if (kind == IntegrationKind.AzureMonitor)
        {
            var tenant = Text("tenantId");
            var client = Text("clientId");
            var workspace = Text("workspaceId");
            if (!Guid.TryParse(tenant, out _)) errors["tenantId"] = ["The tenant id must be a GUID (Microsoft Entra ID, Overview page)."];
            if (!Guid.TryParse(client, out _)) errors["clientId"] = ["The client id must be the GUID of the app registration."];
            if (!Guid.TryParse(workspace, out _)) errors["workspaceId"] = ["The workspace id must be the GUID of the Log Analytics workspace."];
            var query = Text("query") is { Length: > 0 } q ? q : DefaultAzureQuery;
            if (query.Length > 4000) errors["query"] = ["The query must be at most 4000 characters."];
            if (string.IsNullOrEmpty(secret) && !hasStoredSecret) errors["secret"] = ["The app registration's client secret is required."];
            return (errors, new { tenantId = tenant?.ToLowerInvariant(), clientId = client?.ToLowerInvariant(), workspaceId = workspace?.ToLowerInvariant(), query }, true);
        }

        var baseUrl = Text("baseUrl")?.TrimEnd('/');
        if (baseUrl is null || baseUrl.Length > 500 || !Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps
            || uri.UserInfo.Length > 0 || uri.Query.Length > 0 || uri.Fragment.Length > 0)
            errors["baseUrl"] = ["The address must be an https:// URL without a user name, query or fragment."];

        var auth = Text("auth") ?? AuthNone;
        var allowed = kind == IntegrationKind.Elastic ? new[] { AuthNone, AuthBearer, AuthBasic, AuthApiKey } : [AuthNone, AuthBearer, AuthBasic];
        if (!allowed.Contains(auth)) errors["auth"] = [$"Authentication must be one of: {string.Join(", ", allowed)}."];
        var usesSecret = auth != AuthNone;
        if (!usesSecret && !string.IsNullOrEmpty(secret)) errors["secret"] = ["No credential is sent when authentication is \"none\". Leave it empty."];
        else if (usesSecret && string.IsNullOrEmpty(secret) && !hasStoredSecret) errors["secret"] = ["A credential is required for this authentication."];
        else if (auth == AuthBasic && !string.IsNullOrEmpty(secret) && secret.IndexOf(':') is < 1)
            errors["secret"] = ["Basic authentication needs the credential as user:password."];

        object config;
        switch (kind)
        {
            case IntegrationKind.Prometheus:
                var queries = new List<object>();
                if (s.ValueKind != JsonValueKind.Object || !s.TryGetProperty("queries", out var list) || list.ValueKind != JsonValueKind.Array
                    || list.GetArrayLength() is < 1 or > MaxQueries)
                    errors["queries"] = [$"Add between 1 and {MaxQueries} queries."];
                else
                    foreach (var item in list.EnumerateArray())
                    {
                        var name = item.ValueKind == JsonValueKind.Object && item.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString()!.Trim() : "";
                        var promql = item.ValueKind == JsonValueKind.Object && item.TryGetProperty("query", out var q) && q.ValueKind == JsonValueKind.String ? q.GetString()!.Trim() : "";
                        if (name.Length is < 1 or > 80 || promql.Length is < 1 or > 2000)
                        {
                            errors["queries"] = ["Each query needs a name (up to 80 characters) and a PromQL expression (up to 2000)."];
                            break;
                        }
                        queries.Add(new { name, query = promql });
                    }
                config = new { baseUrl, auth, queries };
                break;
            case IntegrationKind.Loki:
                var logql = Text("query") is { Length: > 0 } lq ? lq : DefaultLokiQuery;
                if (logql.Length > 2000) errors["query"] = ["The LogQL query must be at most 2000 characters."];
                var serviceLabel = Text("serviceLabel") is { Length: > 0 } sl ? sl : "service_name";
                var levelLabel = Text("levelLabel") is { Length: > 0 } ll ? ll : "level";
                if (!Label().IsMatch(serviceLabel) || !Label().IsMatch(levelLabel))
                    errors["labels"] = ["Label names use letters, digits and underscores, and do not start with a digit."];
                config = new { baseUrl, auth, query = logql, serviceLabel, levelLabel };
                break;
            default: // Elastic
                var index = Text("index") is { Length: > 0 } ix ? ix : DefaultElasticIndex;
                if (!Index().IsMatch(index)) errors["index"] = ["The index pattern may use lower-case letters, digits, *, -, _, . and commas, and may not start with - or _."];
                var fields = new Dictionary<string, string?>
                {
                    ["timestamp"] = "@timestamp", ["message"] = "message", ["level"] = "log.level", ["service"] = "service.name", ["requestId"] = "trace.id"
                };
                if (s.ValueKind == JsonValueKind.Object && s.TryGetProperty("fields", out var given) && given.ValueKind == JsonValueKind.Object)
                    foreach (var key in fields.Keys.ToList())
                        if (given.TryGetProperty(key, out var f) && f.ValueKind == JsonValueKind.String && f.GetString()!.Trim() is { Length: > 0 } name)
                        {
                            if (!Field().IsMatch(name)) errors["fields"] = ["Field names use letters, digits, @, _ and dots."];
                            fields[key] = name;
                        }
                config = new { baseUrl, auth, index, fields };
                break;
        }
        return (errors, config, usesSecret);
    }

    /// <summary>Adds the source's authentication to a request. Nothing is added for "none".</summary>
    public static void Apply(HttpRequestMessage request, string auth, string? secret)
    {
        if (string.IsNullOrEmpty(secret)) return;
        request.Headers.Authorization = auth switch
        {
            AuthBearer => new AuthenticationHeaderValue("Bearer", secret),
            AuthBasic => new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes(secret))),
            AuthApiKey => new AuthenticationHeaderValue("ApiKey", secret),
            _ => null
        };
    }

    [GeneratedRegex("^[A-Za-z_][A-Za-z0-9_]{0,99}$")]
    private static partial Regex Label();

    [GeneratedRegex("^[a-z0-9*][a-z0-9*_.,-]{0,199}$")]
    private static partial Regex Index();

    [GeneratedRegex("^[A-Za-z0-9_@][A-Za-z0-9_@.]{0,99}$")]
    private static partial Regex Field();
}
