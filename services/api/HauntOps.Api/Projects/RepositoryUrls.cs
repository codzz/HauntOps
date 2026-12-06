using System.Text.RegularExpressions;
using HauntOps.Domain;

namespace HauntOps.Api.Projects;

/// <summary>
/// Repository URLs as users paste them (browser URLs of a branch or file, <c>.git</c> clone URLs, SSH remotes, www.) are
/// normalised to <c>https://github.com/&lt;owner&gt;/&lt;repo&gt;</c>, the only form the worker reads. A github.com URL
/// that does not name a repository is refused up front instead of failing later during discovery.
/// </summary>
public static partial class RepositoryUrls
{
    public const string GitHubFormat = "Use a GitHub repository URL such as https://github.com/owner/repo.";

    /// <summary>Null input means "no repository". Returns the stored URL, or an error message.</summary>
    public static (string? Url, string? Error) Normalize(string? input)
    {
        if (string.IsNullOrWhiteSpace(input)) return (null, null);
        var url = input.Trim();
        if (url.Length > 2000) return (null, "Repository URL must be 2000 characters or fewer.");

        var ssh = SshRemote().Match(url);
        if (ssh.Success) return GitHub(ssh.Groups["path"].Value);
        if (url.StartsWith("git@github.com:", StringComparison.OrdinalIgnoreCase)) return (null, GitHubFormat);

        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
            return (null, "Repository URL must be a valid http(s) URL.");
        if (uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase) || uri.Host.Equals("www.github.com", StringComparison.OrdinalIgnoreCase))
            return GitHub(uri.AbsolutePath);
        return (url, null);
    }

    public static RepositoryKind KindOf(string? normalizedUrl) =>
        normalizedUrl is null ? RepositoryKind.None
        : normalizedUrl.StartsWith("https://github.com/", StringComparison.Ordinal) ? RepositoryKind.GitHub
        : RepositoryKind.Unsupported;

    private static (string? Url, string? Error) GitHub(string path)
    {
        var segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length < 2) return (null, GitHubFormat);
        var owner = segments[0];
        var repo = segments[1].EndsWith(".git", StringComparison.OrdinalIgnoreCase) ? segments[1][..^4] : segments[1];
        if (!Owner().IsMatch(owner) || !Repo().IsMatch(repo)) return (null, GitHubFormat);
        return ($"https://github.com/{owner}/{repo}", null);
    }

    // The same character rules as the worker (services/ai-worker/hauntops_worker/repos/github.py).
    [GeneratedRegex("^[A-Za-z0-9](?:[A-Za-z0-9-]{0,38})$")]
    private static partial Regex Owner();

    [GeneratedRegex("^[A-Za-z0-9._-]{1,100}$")]
    private static partial Regex Repo();

    [GeneratedRegex("^git@github\\.com:(?<path>[^/]+/[^/]+?)/?$", RegexOptions.IgnoreCase)]
    private static partial Regex SshRemote();
}
