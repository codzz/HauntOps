using System.Text.RegularExpressions;
using HauntOps.Domain;

namespace HauntOps.Api.Projects;

/// <summary>
/// Repository URLs as users paste them (browser URLs of a branch, file or merge request, <c>.git</c> clone URLs, SSH remotes,
/// www.) are normalised to the one form the worker reads for each host:
/// <list type="bullet">
/// <item><c>https://github.com/{owner}/{repo}</c> (GitHub)</item>
/// <item><c>https://gitlab.com/{group/…/project}</c> or <c>https://{host}/{group/…/project}</c> (GitLab, self-hosted when the owner says so)</item>
/// <item><c>https://dev.azure.com/{org}/{project}/_git/{repo}</c> (Azure DevOps, including *.visualstudio.com)</item>
/// <item><c>https://{host}/{owner}/{repo}</c> (GitHub Enterprise Server, when the owner says so)</item>
/// </list>
/// A URL of a known host that does not name a repository is refused up front instead of failing later during discovery.
/// </summary>
public static partial class RepositoryUrls
{
    public const string GitHubFormat = "Use a GitHub repository URL such as https://github.com/owner/repo.";
    public const string GitLabFormat = "Use a GitLab project URL such as https://gitlab.com/group/project.";
    public const string AzureFormat = "Use an Azure DevOps repository URL such as https://dev.azure.com/organization/project/_git/repository.";
    public const string HostGitLab = "GitLab";
    public const string HostGitHubEnterprise = "GitHubEnterprise";

    /// <summary>
    /// Null input means "no repository". <paramref name="host"/> says what a server other than github.com, gitlab.com and
    /// Azure DevOps runs: "GitLab" or "GitHubEnterprise"; without it such a URL is stored as Unsupported.
    /// </summary>
    public static (string? Url, RepositoryKind Kind, string? Error) Normalize(string? input, string? host = null)
    {
        if (string.IsNullOrWhiteSpace(input)) return (null, RepositoryKind.None, null);
        var url = input.Trim();
        if (url.Length > 2000) return Fail("Repository URL must be 2000 characters or fewer.");
        if (!string.IsNullOrWhiteSpace(host) && host is not (HostGitLab or HostGitHubEnterprise))
            return Fail("The repository host type must be GitLab or GitHubEnterprise.");

        var ssh = SshRemote().Match(url);
        if (ssh.Success)
        {
            var sshHost = ssh.Groups["host"].Value.ToLowerInvariant();
            if (sshHost == "github.com") return GitHub(ssh.Groups["path"].Value);
            if (sshHost == "gitlab.com") return GitLab("https://gitlab.com", ssh.Groups["path"].Value);
        }
        if (url.StartsWith("git@", StringComparison.OrdinalIgnoreCase))
            return Fail("Use the repository's https:// address.");

        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
            return Fail("Repository URL must be a valid http(s) URL.");
        var hostName = uri.Host.ToLowerInvariant();
        if (hostName is "github.com" or "www.github.com") return GitHub(uri.AbsolutePath);
        if (hostName is "gitlab.com" or "www.gitlab.com") return GitLab("https://gitlab.com", uri.AbsolutePath);
        if (hostName == "dev.azure.com") return Azure(uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries));
        if (hostName.EndsWith(".visualstudio.com", StringComparison.Ordinal))
            return Azure([hostName[..^".visualstudio.com".Length], .. uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries)]);

        if (string.IsNullOrWhiteSpace(host)) return (url, RepositoryKind.Unsupported, null);
        if (uri.Scheme != Uri.UriSchemeHttps) return Fail("A self-hosted repository address must use HTTPS.");
        var origin = $"https://{uri.Authority.ToLowerInvariant()}";
        return host == HostGitLab ? GitLab(origin, uri.AbsolutePath) : GitHubEnterprise(origin, uri.AbsolutePath);
    }

    /// <summary>True for kinds whose host the project owner typed in, which must pass the outbound guard.</summary>
    public static bool IsSelfHosted(string url, RepositoryKind kind) =>
        kind == RepositoryKind.GitHubEnterprise || (kind == RepositoryKind.GitLab && !url.StartsWith("https://gitlab.com/", StringComparison.Ordinal));

    private static (string?, RepositoryKind, string?) Fail(string error) => (null, RepositoryKind.None, error);

    private static (string?, RepositoryKind, string?) GitHub(string path)
    {
        var (owner, repo) = OwnerAndRepo(path);
        return owner is null ? Fail(GitHubFormat) : ($"https://github.com/{owner}/{repo}", RepositoryKind.GitHub, null);
    }

    private static (string?, RepositoryKind, string?) GitHubEnterprise(string origin, string path)
    {
        var (owner, repo) = OwnerAndRepo(path);
        return owner is null
            ? Fail("Use a GitHub Enterprise repository URL such as https://github.example.com/owner/repo.")
            : ($"{origin}/{owner}/{repo}", RepositoryKind.GitHubEnterprise, null);
    }

    private static (string? Owner, string? Repo) OwnerAndRepo(string path)
    {
        var segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length < 2) return (null, null);
        var owner = segments[0];
        var repo = StripGit(segments[1]);
        return Owner().IsMatch(owner) && Repo().IsMatch(repo) ? (owner, repo) : (null, null);
    }

    // A GitLab project path is one or more groups and the project. Browser URLs put "/-/" before the page they show.
    private static (string?, RepositoryKind, string?) GitLab(string origin, string path)
    {
        var cut = path.IndexOf("/-/", StringComparison.Ordinal);
        if (cut >= 0) path = path[..cut];
        var segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries).ToList();
        if (segments.Count < 2) return Fail(origin == "https://gitlab.com" ? GitLabFormat : "Use a GitLab project URL such as https://gitlab.example.com/group/project.");
        segments[^1] = StripGit(segments[^1]);
        if (segments.Count > 20 || !segments.All(s => GitLabSegment().IsMatch(s))) return Fail(GitLabFormat);
        return ($"{origin}/{string.Join('/', segments)}", RepositoryKind.GitLab, null);
    }

    // segments: organization, [DefaultCollection], project, "_git", repository, … (anything after the repository is a page).
    private static (string?, RepositoryKind, string?) Azure(string[] segments)
    {
        var list = segments.ToList();
        if (list.Count > 1 && list[1].Equals("DefaultCollection", StringComparison.OrdinalIgnoreCase)) list.RemoveAt(1);
        if (list.Count < 4 || list[2] != "_git") return Fail(AzureFormat);
        var parts = new[] { list[0], list[1], list[3] }.Select(Uri.UnescapeDataString).ToArray();
        if (parts.Any(p => p.Length is 0 or > 200 || p.Contains('/') || p.Any(char.IsControl))) return Fail(AzureFormat);
        var (org, project, repo) = (parts[0], parts[1], parts[2]);
        return ($"https://dev.azure.com/{Uri.EscapeDataString(org)}/{Uri.EscapeDataString(project)}/_git/{Uri.EscapeDataString(repo)}",
            RepositoryKind.AzureDevOps, null);
    }

    private static string StripGit(string name) => name.EndsWith(".git", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;

    // The same character rules as the worker (services/ai-worker/hauntops_worker/repos/github.py).
    [GeneratedRegex("^[A-Za-z0-9](?:[A-Za-z0-9-]{0,38})$")]
    private static partial Regex Owner();

    [GeneratedRegex("^[A-Za-z0-9._-]{1,100}$")]
    private static partial Regex Repo();

    [GeneratedRegex("^[A-Za-z0-9_.][A-Za-z0-9_.-]{0,254}$")]
    private static partial Regex GitLabSegment();

    [GeneratedRegex("^git@(?<host>github\\.com|gitlab\\.com):(?<path>[^/].*?)/?$", RegexOptions.IgnoreCase)]
    private static partial Regex SshRemote();
}
