using System.Text.Json;
using System.Text.RegularExpressions;
using HauntOps.Domain;

namespace HauntOps.Api.Integrations;

/// <summary>
/// Settings of the CI/CD sources. GitHub Actions, GitLab CI and Azure Pipelines read through the project's repository
/// host and its saved token, so they store only which pipelines count as deployments. Jenkins has its own server,
/// credential and job list.
/// </summary>
public static partial class DeploymentSettings
{
    public const int MaxPipelines = 20;

    public static bool IsDeployment(IntegrationKind kind) =>
        kind is IntegrationKind.GitHubActions or IntegrationKind.GitLabCi or IntegrationKind.AzurePipelines or IntegrationKind.Jenkins;

    /// <summary>The repository integration whose token a host CI kind uses, or null for Jenkins.</summary>
    public static IntegrationKind? HostKind(IntegrationKind kind) => kind switch
    {
        IntegrationKind.GitHubActions => IntegrationKind.GitHub,
        IntegrationKind.GitLabCi => IntegrationKind.GitLab,
        IntegrationKind.AzurePipelines => IntegrationKind.AzureDevOps,
        _ => null
    };

    /// <summary>Whether a host CI kind belongs to a project whose repository is on this kind of host.</summary>
    public static bool MatchesRepository(IntegrationKind kind, RepositoryKind repository) => kind switch
    {
        IntegrationKind.GitHubActions => repository is RepositoryKind.GitHub or RepositoryKind.GitHubEnterprise,
        IntegrationKind.GitLabCi => repository == RepositoryKind.GitLab,
        IntegrationKind.AzurePipelines => repository == RepositoryKind.AzureDevOps,
        _ => true
    };

    public static (Dictionary<string, string[]> Errors, object Config, bool UsesSecret) Validate(
        IntegrationKind kind, JsonElement? settings, string? secret, bool hasStoredSecret, Project project)
    {
        var errors = new Dictionary<string, string[]>();
        var s = settings is { ValueKind: JsonValueKind.Object } value ? value : default;
        string? Text(string name) => s.ValueKind == JsonValueKind.Object && s.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String
            ? p.GetString()!.Trim() : null;
        List<string>? Names(string name)
        {
            if (s.ValueKind != JsonValueKind.Object || !s.TryGetProperty(name, out var list) || list.ValueKind == JsonValueKind.Null) return [];
            if (list.ValueKind != JsonValueKind.Array) return null;
            var names = list.EnumerateArray().Select(n => n.ValueKind == JsonValueKind.String ? n.GetString()!.Trim() : "").ToList();
            return names.Count <= MaxPipelines && names.All(n => n.Length is > 0 and <= 200) ? names.Distinct().ToList() : null;
        }

        if (kind != IntegrationKind.Jenkins)
        {
            if (!MatchesRepository(kind, project.RepositoryKind))
                errors["repository"] = [$"{Label(kind)} reads through the project's repository host. Connect a {HostLabel(kind)} repository first."];
            if (!string.IsNullOrEmpty(secret))
                errors["secret"] = [$"{Label(kind)} uses the {HostLabel(kind)} integration's token; it has no credential of its own."];
            var pipelines = Names("pipelines");
            if (pipelines is null) errors["pipelines"] = [$"List up to {MaxPipelines} pipeline names of at most 200 characters, or none for every run on the default branch."];
            return (errors, new { pipelines = pipelines ?? [] }, false);
        }

        var baseUrl = Text("baseUrl")?.TrimEnd('/');
        if (baseUrl is null || baseUrl.Length > 500 || !Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps
            || uri.UserInfo.Length > 0 || uri.Query.Length > 0 || uri.Fragment.Length > 0)
            errors["baseUrl"] = ["The address must be an https:// URL without a user name, query or fragment."];
        var auth = Text("auth") ?? ObservabilitySettings.AuthNone;
        if (auth is not (ObservabilitySettings.AuthNone or ObservabilitySettings.AuthBasic)) errors["auth"] = ["Authentication must be none or basic."];
        var usesSecret = auth == ObservabilitySettings.AuthBasic;
        if (!usesSecret && !string.IsNullOrEmpty(secret)) errors["secret"] = ["No credential is sent when authentication is \"none\". Leave it empty."];
        else if (usesSecret && string.IsNullOrEmpty(secret) && !hasStoredSecret) errors["secret"] = ["A Jenkins user name and API token are required."];
        else if (usesSecret && !string.IsNullOrEmpty(secret) && secret.IndexOf(':') is < 1)
            errors["secret"] = ["Enter the credential as user:token (a Jenkins API token, not the password)."];
        var jobs = Names("jobs");
        if (jobs is null || jobs.Count == 0 || !jobs.All(j => JobName().IsMatch(j) && j.Split('/').All(p => p is not ("." or ".."))))
            errors["jobs"] = ["List 1 to 20 Jenkins job names; folders are written folder/job. Letters, digits, spaces and . _ ( ) - only."];
        return (errors, new { baseUrl, auth, jobs = jobs ?? [] }, usesSecret);
    }

    /// <summary>The URL path of a Jenkins job: "team/api deploy" becomes /job/team/job/api%20deploy.</summary>
    public static string JenkinsJobPath(string job) => string.Concat(job.Split('/').Select(p => "/job/" + Uri.EscapeDataString(p)));

    public static string Label(IntegrationKind kind) => kind switch
    {
        IntegrationKind.GitHubActions => "GitHub Actions",
        IntegrationKind.GitLabCi => "GitLab CI",
        IntegrationKind.AzurePipelines => "Azure Pipelines",
        _ => "Jenkins"
    };

    private static string HostLabel(IntegrationKind kind) => kind switch
    {
        IntegrationKind.GitHubActions => "GitHub",
        IntegrationKind.GitLabCi => "GitLab",
        _ => "Azure DevOps"
    };

    [GeneratedRegex(@"^[A-Za-z0-9 ._()-]+(/[A-Za-z0-9 ._()-]+)*$")]
    private static partial Regex JobName();
}
