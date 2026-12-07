using System.Net;
using System.Text.Json;
using HauntOps.Domain;

namespace HauntOps.Api.Integrations;

/// <summary>Read-only connection checks of the log and metric sources. One or two GETs (Azure Monitor signs in first).</summary>
public sealed partial class ConnectionTester
{
    public const string AzureLoginHost = "https://login.microsoftonline.com";
    public const string AzureLogAnalyticsHost = "https://api.loganalytics.io";

    private async Task<ConnectionResult> ObservabilityAsync(Integration integration, string secret, CancellationToken ct)
    {
        if (integration.Kind == IntegrationKind.AzureMonitor) return await AzureMonitorAsync(integration, secret, ct);

        using var config = JsonDocument.Parse(integration.Config);
        var root = config.RootElement;
        var baseUrl = root.GetProperty("baseUrl").GetString()!;
        var auth = root.GetProperty("auth").GetString()!;
        // The server is checked again at every test: DNS may have changed since it was saved.
        if (await guard.CheckAsync(new Uri(baseUrl), ct) is { } refused) return new ConnectionResult(IntegrationStatus.Failed, refused);

        var (name, path) = integration.Kind switch
        {
            IntegrationKind.Prometheus => ("Prometheus", "/api/v1/status/buildinfo"),
            IntegrationKind.Loki => ("Loki", "/loki/api/v1/labels"),
            _ => ("Elastic", $"/{Uri.EscapeDataString(root.GetProperty("index").GetString()!).Replace("%2A", "*").Replace("%2C", ",")}/_count")
        };
        using var request = new HttpRequestMessage(HttpMethod.Get, baseUrl + path);
        request.Headers.Accept.ParseAdd("application/json");
        ObservabilitySettings.Apply(request, auth, secret);
        using var response = await httpFactory.CreateClient(HttpClientName).SendAsync(request, ct);
        var body = await response.Content.ReadAsStringAsync(ct);

        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            return new ConnectionResult(IntegrationStatus.Failed,
                auth == ObservabilitySettings.AuthNone
                    ? $"{name} asks for authentication (HTTP {(int)response.StatusCode}). Choose bearer or basic authentication and save a credential."
                    : $"{name} refused the credential (HTTP {(int)response.StatusCode}).");
        if (integration.Kind == IntegrationKind.Elastic && response.StatusCode == HttpStatusCode.NotFound)
            return new ConnectionResult(IntegrationStatus.Failed, $"Elastic has no index matching {root.GetProperty("index").GetString()} (HTTP 404).");
        if (response.StatusCode != HttpStatusCode.OK)
            return new ConnectionResult(IntegrationStatus.Failed, $"{name} answered HTTP {(int)response.StatusCode}.");

        var json = TryParse(body);
        if (json is null) return new ConnectionResult(IntegrationStatus.Failed, NotTheApi(name));
        using (json)
        {
            var r = json.RootElement;
            switch (integration.Kind)
            {
                case IntegrationKind.Prometheus when Success(r):
                    var version = r.TryGetProperty("data", out var d) && d.ValueKind == JsonValueKind.Object && d.TryGetProperty("version", out var v) ? v.GetString() : null;
                    return new ConnectionResult(IntegrationStatus.Connected, $"Prometheus {version ?? "(version not reported)"} answered. HauntOps only runs read queries.");
                case IntegrationKind.Loki when Success(r):
                    return new ConnectionResult(IntegrationStatus.Connected, "Loki answered. HauntOps only runs read queries.");
                case IntegrationKind.Elastic when r.ValueKind == JsonValueKind.Object && r.TryGetProperty("count", out var c) && c.ValueKind == JsonValueKind.Number:
                    return new ConnectionResult(IntegrationStatus.Connected,
                        $"Elastic answered: {c.GetInt64()} documents in {root.GetProperty("index").GetString()}. HauntOps only searches; a read-only key is enough.");
                default:
                    return new ConnectionResult(IntegrationStatus.Failed, NotTheApi(name));
            }
        }
    }

    private async Task<ConnectionResult> AzureMonitorAsync(Integration integration, string secret, CancellationToken ct)
    {
        using var config = JsonDocument.Parse(integration.Config);
        var root = config.RootElement;
        var tenant = root.GetProperty("tenantId").GetString()!;
        var workspace = root.GetProperty("workspaceId").GetString()!;
        var client = httpFactory.CreateClient(HttpClientName);

        using var tokenRequest = new HttpRequestMessage(HttpMethod.Post, $"{AzureLoginHost}/{Uri.EscapeDataString(tenant)}/oauth2/v2.0/token")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "client_credentials",
                ["client_id"] = root.GetProperty("clientId").GetString()!,
                ["client_secret"] = secret,
                ["scope"] = $"{AzureLogAnalyticsHost}/.default",
            })
        };
        using var tokenResponse = await client.SendAsync(tokenRequest, ct);
        if (tokenResponse.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized)
            return new ConnectionResult(IntegrationStatus.Failed, "Microsoft Entra ID refused the client id or secret, or the tenant id is wrong.");
        using var token = TryParse(await tokenResponse.Content.ReadAsStringAsync(ct));
        if (tokenResponse.StatusCode != HttpStatusCode.OK || token is null || !token.RootElement.TryGetProperty("access_token", out var access)
            || access.GetString() is not { Length: > 0 } accessToken)
            return new ConnectionResult(IntegrationStatus.Failed, $"Microsoft Entra ID answered HTTP {(int)tokenResponse.StatusCode} without a token.");

        using var query = new HttpRequestMessage(HttpMethod.Get,
            $"{AzureLogAnalyticsHost}/v1/workspaces/{Uri.EscapeDataString(workspace)}/query?query={Uri.EscapeDataString("print 1")}&timespan=PT5M");
        query.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await client.SendAsync(query, ct);
        return response.StatusCode switch
        {
            HttpStatusCode.OK => new ConnectionResult(IntegrationStatus.Connected,
                "Signed in and ran a test query on the workspace. HauntOps only reads; the Log Analytics Reader role is enough."),
            HttpStatusCode.Forbidden => new ConnectionResult(IntegrationStatus.Failed, "Signed in, but the app may not read this workspace (HTTP 403). Give it the Log Analytics Reader role."),
            HttpStatusCode.NotFound => new ConnectionResult(IntegrationStatus.Failed, "The Log Analytics workspace was not found (HTTP 404). Check the workspace id."),
            _ => new ConnectionResult(IntegrationStatus.Failed, $"Log Analytics answered HTTP {(int)response.StatusCode}.")
        };
    }

    private static bool Success(JsonElement r) =>
        r.ValueKind == JsonValueKind.Object && r.TryGetProperty("status", out var s) && s.ValueKind == JsonValueKind.String && s.GetString() == "success";

    private static string NotTheApi(string name) =>
        $"The address answered, but not the {name} API (a sign-in page or a proxy, perhaps). Check the address and authentication.";

    private static JsonDocument? TryParse(string body)
    {
        try
        {
            return JsonDocument.Parse(body);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
