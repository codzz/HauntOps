using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using HauntOps.Domain;

namespace HauntOps.Api.Integrations;

/// <summary>
/// Read-only connection checks of the CI/CD sources. Host kinds call the repository host with the host integration's
/// token (passed in as the secret; empty means anonymous). Jenkins asks for each listed job.
/// </summary>
public sealed partial class ConnectionTester
{
    private async Task<ConnectionResult> DeploymentAsync(Integration integration, Project project, string secret, CancellationToken ct)
    {
        var client = httpFactory.CreateClient(HttpClientName);
        switch (integration.Kind)
        {
            case IntegrationKind.GitHubActions:
            {
                if (ParseGitHubRepository(project.RepositoryUrl, project.RepositoryKind) is not var (owner, repo))
                    return new ConnectionResult(IntegrationStatus.Failed, "The project's repository is not on GitHub or GitHub Enterprise.");
                var apiBase = GitHubApiBase(null, project);
                if (project.RepositoryKind == RepositoryKind.GitHubEnterprise && await RefusedAsync(project.RepositoryUrl!, apiBase, ct) is { } refused) return refused;
                using var request = new HttpRequestMessage(HttpMethod.Get, $"{apiBase}/repos/{owner}/{repo}/actions/runs?per_page=1");
                request.Headers.Accept.ParseAdd("application/vnd.github+json");
                request.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
                if (secret.Length > 0) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", secret);
                using var response = await client.SendAsync(request, ct);
                return await RunsAnswerAsync(response, "GitHub Actions", "workflow_runs", secret.Length > 0
                    ? "the token lacks Actions: read"
                    : "the repository is private: save a GitHub token with Actions: read and Contents: read", ct);
            }
            case IntegrationKind.GitLabCi:
            {
                if (ParseGitLabRepository(project.RepositoryUrl) is not var (baseUrl, path))
                    return new ConnectionResult(IntegrationStatus.Failed, "The project's repository is not a GitLab project.");
                if (!baseUrl.Equals("https://gitlab.com", StringComparison.OrdinalIgnoreCase) && await RefusedAsync(baseUrl, baseUrl, ct) is { } refused) return refused;
                using var request = new HttpRequestMessage(HttpMethod.Get, $"{baseUrl}/api/v4/projects/{Uri.EscapeDataString(path)}/pipelines?per_page=1");
                if (secret.Length > 0) request.Headers.Add("PRIVATE-TOKEN", secret);
                using var response = await client.SendAsync(request, ct);
                return await RunsAnswerAsync(response, "GitLab CI", null, "the token lacks read_api, or the project is private", ct);
            }
            case IntegrationKind.AzurePipelines:
            {
                if (ParseAzureRepository(project.RepositoryUrl) is not var (org, azureProject, _))
                    return new ConnectionResult(IntegrationStatus.Failed, "The project's repository is not an Azure DevOps repository.");
                using var request = new HttpRequestMessage(HttpMethod.Get,
                    $"https://dev.azure.com/{Uri.EscapeDataString(org)}/{Uri.EscapeDataString(azureProject)}/_apis/build/builds?$top=1&api-version=7.1");
                request.Headers.Accept.ParseAdd("application/json");
                if (secret.Length > 0) request.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($":{secret}")));
                using var response = await client.SendAsync(request, ct);
                if (response.StatusCode is HttpStatusCode.NonAuthoritativeInformation or HttpStatusCode.Redirect)
                    return new ConnectionResult(IntegrationStatus.Failed, "Azure DevOps sent a sign-in page: save an Azure DevOps token with Build (Read).");
                return await RunsAnswerAsync(response, "Azure Pipelines", "value", "the token lacks Build (Read)", ct);
            }
            default:
                return await JenkinsAsync(integration, secret, client, ct);
        }
    }

    private async Task<ConnectionResult> JenkinsAsync(Integration integration, string secret, HttpClient client, CancellationToken ct)
    {
        using var config = JsonDocument.Parse(integration.Config);
        var baseUrl = config.RootElement.GetProperty("baseUrl").GetString()!;
        if (await guard.CheckAsync(new Uri(baseUrl), ct) is { } refused) return new ConnectionResult(IntegrationStatus.Failed, refused);
        var jobs = config.RootElement.GetProperty("jobs").EnumerateArray().Select(j => j.GetString()!).ToList();
        foreach (var job in jobs)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"{baseUrl}{DeploymentSettings.JenkinsJobPath(job)}/api/json?tree=name");
            request.Headers.Accept.ParseAdd("application/json");
            ObservabilitySettings.Apply(request, config.RootElement.GetProperty("auth").GetString()!, secret);
            using var response = await client.SendAsync(request, ct);
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                return new ConnectionResult(IntegrationStatus.Failed, $"Jenkins refused access to {job} (HTTP {(int)response.StatusCode}). Check the user name and API token.");
            if (response.StatusCode == HttpStatusCode.NotFound)
                return new ConnectionResult(IntegrationStatus.Failed, $"Jenkins has no job {job} (HTTP 404).");
            if (response.StatusCode != HttpStatusCode.OK)
                return new ConnectionResult(IntegrationStatus.Failed, $"Jenkins answered HTTP {(int)response.StatusCode} for {job}.");
            using var body = TryParse(await response.Content.ReadAsStringAsync(ct));
            if (body is null || body.RootElement.ValueKind != JsonValueKind.Object) return new ConnectionResult(IntegrationStatus.Failed, NotTheApi("Jenkins"));
        }
        return new ConnectionResult(IntegrationStatus.Connected, $"Jenkins answered for {jobs.Count} job(s). HauntOps only reads build history.");
    }

    private static async Task<ConnectionResult> RunsAnswerAsync(HttpResponseMessage response, string name, string? listProperty, string forbiddenHint, CancellationToken ct)
    {
        switch (response.StatusCode)
        {
            case HttpStatusCode.OK:
                using (var body = TryParse(await response.Content.ReadAsStringAsync(ct)))
                {
                    var r = body?.RootElement;
                    var ok = listProperty is null
                        ? r?.ValueKind == JsonValueKind.Array
                        : r?.ValueKind == JsonValueKind.Object && r.Value.TryGetProperty(listProperty, out var list) && list.ValueKind == JsonValueKind.Array;
                    return ok
                        ? new ConnectionResult(IntegrationStatus.Connected, $"{name} history can be read. HauntOps only reads it.")
                        : new ConnectionResult(IntegrationStatus.Failed, NotTheApi(name));
                }
            case HttpStatusCode.Unauthorized:
                return new ConnectionResult(IntegrationStatus.Failed, $"{name}: the token was refused (HTTP 401).");
            case HttpStatusCode.Forbidden:
            case HttpStatusCode.NotFound:
                return new ConnectionResult(IntegrationStatus.Failed, $"{name} history could not be read (HTTP {(int)response.StatusCode}): {forbiddenHint}.");
            default:
                return new ConnectionResult(IntegrationStatus.Failed, $"{name} answered HTTP {(int)response.StatusCode}.");
        }
    }
}
