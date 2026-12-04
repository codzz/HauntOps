using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using HauntOps.Domain;

namespace HauntOps.Api.Integrations;

/// <summary>The outcome of a connection test. Null status means nothing was called (see Message).</summary>
public record ConnectionResult(IntegrationStatus? Status, string Message);

/// <summary>
/// Read-only connection checks. Each one makes a single GET with the stored credential and reports what the provider
/// answered. Messages never contain the credential, and response bodies are not logged.
/// </summary>
public sealed partial class ConnectionTester(IHttpClientFactory httpFactory, IConfiguration configuration)
{
    public const string HttpClientName = "integrations";

    public async Task<ConnectionResult> TestAsync(Integration integration, Project project, string secret, CancellationToken ct)
    {
        try
        {
            return integration.Kind switch
            {
                IntegrationKind.GitHub => await GitHubAsync(project, secret, ct),
                IntegrationKind.Jira => await JiraAsync(integration, secret, ct),
                IntegrationKind.Slack => new ConnectionResult(null,
                    "Not tested: Slack incoming webhooks have no read-only check, and a test would post a message to the channel. " +
                    "The webhook URL format is valid. The first approved notification will show whether it works."),
                _ => new ConnectionResult(IntegrationStatus.Failed, "Unknown integration kind.")
            };
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return new ConnectionResult(IntegrationStatus.Failed,
                $"Could not reach {integration.Kind} ({(ex is TaskCanceledException ? "timed out" : ex.GetType().Name)}).");
        }
    }

    private async Task<ConnectionResult> GitHubAsync(Project project, string token, CancellationToken ct)
    {
        if (ParseGitHubRepository(project.RepositoryUrl) is not var (owner, repo))
            return new ConnectionResult(IntegrationStatus.Failed, "The project's repository URL is not a github.com repository.");
        var apiBase = (configuration["Integrations:GitHubApiBase"] ?? "https://api.github.com").TrimEnd('/');
        using var request = new HttpRequestMessage(HttpMethod.Get, $"{apiBase}/repos/{owner}/{repo}");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        request.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
        using var response = await httpFactory.CreateClient(HttpClientName).SendAsync(request, ct);
        switch (response.StatusCode)
        {
            case HttpStatusCode.OK:
                using (var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct)))
                {
                    var root = doc.RootElement;
                    var visibility = root.TryGetProperty("private", out var p) && p.ValueKind == JsonValueKind.True ? "private" : "public";
                    var canPush = root.TryGetProperty("permissions", out var perms) &&
                                  ((perms.TryGetProperty("push", out var push) && push.ValueKind == JsonValueKind.True) ||
                                   (perms.TryGetProperty("admin", out var admin) && admin.ValueKind == JsonValueKind.True));
                    var message = $"Read access to {owner}/{repo} confirmed ({visibility} repository).";
                    if (canPush) message += " The token can also write to the repository; HauntOps only reads, so a read-only token is enough.";
                    return new ConnectionResult(IntegrationStatus.Connected, message);
                }
            case HttpStatusCode.Unauthorized:
                return new ConnectionResult(IntegrationStatus.Failed, "GitHub rejected the token (HTTP 401). It may be expired or revoked.");
            case HttpStatusCode.NotFound:
                return new ConnectionResult(IntegrationStatus.Failed, $"GitHub returned HTTP 404 for {owner}/{repo}: the repository does not exist or the token cannot see it.");
            case HttpStatusCode.Forbidden:
                return new ConnectionResult(IntegrationStatus.Failed, "GitHub refused the request (HTTP 403): rate limited, or the token lacks access to this repository.");
            default:
                return new ConnectionResult(IntegrationStatus.Failed, $"GitHub answered HTTP {(int)response.StatusCode}.");
        }
    }

    private async Task<ConnectionResult> JiraAsync(Integration integration, string token, CancellationToken ct)
    {
        using var config = JsonDocument.Parse(integration.Config);
        var site = config.RootElement.GetProperty("siteUrl").GetString()!.TrimEnd('/');
        var email = config.RootElement.GetProperty("email").GetString()!;
        var key = config.RootElement.GetProperty("projectKey").GetString()!;
        using var request = new HttpRequestMessage(HttpMethod.Get, $"{site}/rest/api/3/project/{Uri.EscapeDataString(key)}");
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{email}:{token}")));
        request.Headers.Accept.ParseAdd("application/json");
        using var response = await httpFactory.CreateClient(HttpClientName).SendAsync(request, ct);
        return response.StatusCode switch
        {
            HttpStatusCode.OK => new ConnectionResult(IntegrationStatus.Connected, $"Access to Jira project {key} confirmed."),
            HttpStatusCode.Unauthorized => new ConnectionResult(IntegrationStatus.Failed, "Jira rejected the email and API token (HTTP 401)."),
            HttpStatusCode.Forbidden => new ConnectionResult(IntegrationStatus.Failed, $"Jira refused access to project {key} (HTTP 403)."),
            HttpStatusCode.NotFound => new ConnectionResult(IntegrationStatus.Failed, $"Jira project {key} was not found, or the account cannot see it (HTTP 404)."),
            _ => new ConnectionResult(IntegrationStatus.Failed, $"Jira answered HTTP {(int)response.StatusCode}.")
        };
    }

    public static (string Owner, string Repo)? ParseGitHubRepository(string? url)
    {
        if (url is null || !Uri.TryCreate(url, UriKind.Absolute, out var uri) || !uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase))
            return null;
        var m = GitHubPath().Match(uri.AbsolutePath);
        return m.Success ? (m.Groups[1].Value, m.Groups[2].Value) : null;
    }

    [GeneratedRegex(@"^/([A-Za-z0-9](?:[A-Za-z0-9-]{0,38}))/([A-Za-z0-9._-]{1,100}?)(?:\.git)?/?$")]
    private static partial Regex GitHubPath();
}
