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
public sealed partial class ConnectionTester(IHttpClientFactory httpFactory, IConfiguration configuration, HauntOps.Api.Security.OutboundGuard guard)
{
    public const string HttpClientName = "integrations";

    public async Task<ConnectionResult> TestAsync(Integration integration, Project project, string secret, CancellationToken ct)
    {
        try
        {
            return integration.Kind switch
            {
                IntegrationKind.GitHub => await GitHubAsync(integration, project, secret, ct),
                IntegrationKind.GitLab => await GitLabAsync(project, secret, ct),
                IntegrationKind.AzureDevOps => await AzureDevOpsAsync(project, secret, ct),
                IntegrationKind.Jira => await JiraAsync(integration, secret, ct),
                IntegrationKind.Slack => new ConnectionResult(null,
                    "Not tested: Slack incoming webhooks have no read-only check, and a test would post a message to the channel. " +
                    "The webhook URL format is valid. The first approved notification will show whether it works."),
                IntegrationKind.Prometheus or IntegrationKind.Loki or IntegrationKind.Elastic or IntegrationKind.AzureMonitor =>
                    await ObservabilityAsync(integration, secret, ct),
                IntegrationKind.GitHubActions or IntegrationKind.GitLabCi or IntegrationKind.AzurePipelines or IntegrationKind.Jenkins =>
                    await DeploymentAsync(integration, project, secret, ct),
                _ => new ConnectionResult(IntegrationStatus.Failed, "Unknown integration kind.")
            };
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return new ConnectionResult(IntegrationStatus.Failed,
                $"Could not reach {integration.Kind} ({(ex is TaskCanceledException ? "timed out" : ex.GetType().Name)}).");
        }
    }

    private async Task<ConnectionResult> GitHubAsync(Integration integration, Project project, string token, CancellationToken ct)
    {
        if (ParseGitHubRepository(project.RepositoryUrl, project.RepositoryKind) is not var (owner, repo))
            return new ConnectionResult(IntegrationStatus.Failed, "The project's repository URL is not a GitHub or GitHub Enterprise repository.");
        var apiBase = GitHubApiBase(integration, project);
        if (project.RepositoryKind == RepositoryKind.GitHubEnterprise && await RefusedAsync(project.RepositoryUrl!, apiBase, ct) is { } refused)
            return refused;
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

    /// <summary>The API address for a project's GitHub or GitHub Enterprise repository.</summary>
    public string GitHubApiBase(Integration? integration, Project project)
    {
        if (project.RepositoryKind != RepositoryKind.GitHubEnterprise)
            return (configuration["Integrations:GitHubApiBase"] ?? "https://api.github.com").TrimEnd('/');
        if (integration is not null)
        {
            using var config = JsonDocument.Parse(integration.Config);
            if (config.RootElement.TryGetProperty("apiBase", out var api) && api.GetString() is { Length: > 0 } explicitBase) return explicitBase.TrimEnd('/');
        }
        var uri = new Uri(project.RepositoryUrl!);
        return $"https://{uri.Authority}/api/v3";
    }

    private async Task<ConnectionResult> GitLabAsync(Project project, string token, CancellationToken ct)
    {
        if (ParseGitLabRepository(project.RepositoryUrl) is not var (baseUrl, path))
            return new ConnectionResult(IntegrationStatus.Failed, "The project's repository URL is not a GitLab project.");
        if (!baseUrl.Equals("https://gitlab.com", StringComparison.OrdinalIgnoreCase) && await RefusedAsync(baseUrl, baseUrl, ct) is { } refused)
            return refused;
        var client = httpFactory.CreateClient(HttpClientName);
        using var request = new HttpRequestMessage(HttpMethod.Get, $"{baseUrl}/api/v4/projects/{Uri.EscapeDataString(path)}");
        request.Headers.Add("PRIVATE-TOKEN", token);
        using var response = await client.SendAsync(request, ct);
        switch (response.StatusCode)
        {
            case HttpStatusCode.OK:
                break;
            case HttpStatusCode.Unauthorized:
                return new ConnectionResult(IntegrationStatus.Failed, "GitLab refused the token (HTTP 401). It may be expired, revoked or for another GitLab server.");
            case HttpStatusCode.NotFound:
                return new ConnectionResult(IntegrationStatus.Failed, $"GitLab returned HTTP 404 for {path}: the project does not exist or the token cannot see it.");
            case HttpStatusCode.Forbidden:
            case HttpStatusCode.TooManyRequests:
                return new ConnectionResult(IntegrationStatus.Failed, $"GitLab refused the request (HTTP {(int)response.StatusCode}): rate limited, or the token lacks the read_repository scope.");
            default:
                return new ConnectionResult(IntegrationStatus.Failed, $"GitLab answered HTTP {(int)response.StatusCode}.");
        }
        var message = $"Read access to {path} confirmed.";
        using var scopesRequest = new HttpRequestMessage(HttpMethod.Get, $"{baseUrl}/api/v4/personal_access_tokens/self");
        scopesRequest.Headers.Add("PRIVATE-TOKEN", token);
        using var scopes = await client.SendAsync(scopesRequest, ct);
        var granted = scopes.IsSuccessStatusCode ? Scopes(await scopes.Content.ReadAsStringAsync(ct)) : null;
        if (granted is null) message += " GitLab did not say which scopes the token has; read_repository is enough.";
        else if (granted.Contains("api") || granted.Contains("write_repository"))
            message += " The token can also write; HauntOps only reads, so a token with read_repository is enough.";
        return new ConnectionResult(IntegrationStatus.Connected, message);
    }

    private async Task<ConnectionResult> AzureDevOpsAsync(Project project, string pat, CancellationToken ct)
    {
        if (ParseAzureRepository(project.RepositoryUrl) is not var (org, azureProject, repo))
            return new ConnectionResult(IntegrationStatus.Failed, "The project's repository URL is not an Azure DevOps repository.");
        using var request = new HttpRequestMessage(HttpMethod.Get,
            $"https://dev.azure.com/{Uri.EscapeDataString(org)}/{Uri.EscapeDataString(azureProject)}/_apis/git/repositories/{Uri.EscapeDataString(repo)}?api-version=7.1");
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($":{pat}")));
        request.Headers.Accept.ParseAdd("application/json");
        using var response = await httpFactory.CreateClient(HttpClientName).SendAsync(request, ct);
        return response.StatusCode switch
        {
            HttpStatusCode.OK => new ConnectionResult(IntegrationStatus.Connected,
                $"Read access to {azureProject}/{repo} confirmed. Azure DevOps does not report a token's permissions; use a token with Code (Read) only."),
            // Azure DevOps answers a missing or wrong token with a sign-in page and HTTP 203.
            HttpStatusCode.NonAuthoritativeInformation or HttpStatusCode.Redirect or HttpStatusCode.Unauthorized => new ConnectionResult(IntegrationStatus.Failed,
                "Azure DevOps sent a sign-in page instead of the repository: the token is missing, wrong or expired."),
            HttpStatusCode.NotFound => new ConnectionResult(IntegrationStatus.Failed, $"Azure DevOps returned HTTP 404 for {azureProject}/{repo}: it does not exist or the token cannot see it."),
            HttpStatusCode.Forbidden => new ConnectionResult(IntegrationStatus.Failed, "Azure DevOps refused the request (HTTP 403): the token lacks Code (Read)."),
            _ => new ConnectionResult(IntegrationStatus.Failed, $"Azure DevOps answered HTTP {(int)response.StatusCode}.")
        };
    }

    // The scopes GitLab lists for a token, or null when the answer is not the expected JSON (a sign-in page, for example).
    private static List<string>? Scopes(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("scopes", out var s) && s.ValueKind == JsonValueKind.Array
                ? s.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToList()
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // A user-entered server is checked again at every test: DNS may have changed since it was saved.
    private async Task<ConnectionResult?> RefusedAsync(string repositoryUrl, string apiBase, CancellationToken ct)
    {
        foreach (var address in new[] { repositoryUrl, apiBase }.Distinct())
            if (await guard.CheckAsync(new Uri(address), ct) is { } reason) return new ConnectionResult(IntegrationStatus.Failed, reason);
        return null;
    }

    /// <summary>(base URL, project path) of a stored GitLab project URL.</summary>
    public static (string BaseUrl, string Path)? ParseGitLabRepository(string? url)
    {
        if (url is null || !Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps) return null;
        var path = uri.AbsolutePath.Trim('/');
        return path.Contains('/') ? ($"https://{uri.Authority}", path) : null;
    }

    /// <summary>(organization, project, repository), unescaped, of a stored Azure DevOps URL.</summary>
    public static (string Organization, string Project, string Repository)? ParseAzureRepository(string? url)
    {
        if (url is null || !Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Host != "dev.azure.com") return null;
        var s = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return s.Length == 4 && s[2] == "_git" ? (Uri.UnescapeDataString(s[0]), Uri.UnescapeDataString(s[1]), Uri.UnescapeDataString(s[3])) : null;
    }

    /// <summary>Owner and repository of a github.com URL, or of a GitHub Enterprise URL when the project says so.</summary>
    public static (string Owner, string Repo)? ParseGitHubRepository(string? url, RepositoryKind kind)
    {
        if (kind != RepositoryKind.GitHubEnterprise) return ParseGitHubRepository(url);
        if (url is null || !Uri.TryCreate(url, UriKind.Absolute, out var uri)) return null;
        var m = GitHubPath().Match(uri.AbsolutePath);
        return m.Success ? (m.Groups[1].Value, m.Groups[2].Value) : null;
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
