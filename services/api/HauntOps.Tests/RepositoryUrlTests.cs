using HauntOps.Api.Projects;
using HauntOps.Domain;

namespace HauntOps.Tests;

/// <summary>Repository URLs of every supported host, as people paste them, normalised to the form the worker reads.</summary>
public class RepositoryUrlTests
{
    [Theory]
    [InlineData("https://gitlab.com/g/sub/p.git", "https://gitlab.com/g/sub/p")]
    [InlineData("https://gitlab.com/g/p/-/tree/main/src", "https://gitlab.com/g/p")]
    [InlineData("https://gitlab.com/g/p/-/merge_requests/4", "https://gitlab.com/g/p")]
    [InlineData("https://www.gitlab.com/g/p/", "https://gitlab.com/g/p")]
    [InlineData("git@gitlab.com:g/p.git", "https://gitlab.com/g/p")]
    [InlineData("git@gitlab.com:g/sub/p.git", "https://gitlab.com/g/sub/p")]
    public void GitLab_com_urls(string input, string stored)
    {
        var (url, kind, error) = RepositoryUrls.Normalize(input);
        Assert.Null(error);
        Assert.Equal(stored, url);
        Assert.Equal(RepositoryKind.GitLab, kind);
    }

    [Theory]
    [InlineData("https://gitlab.com/g")]
    [InlineData("https://gitlab.com/")]
    public void GitLab_urls_without_a_project_are_refused(string input) =>
        Assert.Equal("Use a GitLab project URL such as https://gitlab.com/group/project.", RepositoryUrls.Normalize(input).Error);

    [Theory]
    [InlineData("https://dev.azure.com/o/p/_git/r", "https://dev.azure.com/o/p/_git/r")]
    [InlineData("https://o@dev.azure.com/o/p/_git/r", "https://dev.azure.com/o/p/_git/r")]
    [InlineData("https://dev.azure.com/o/p/_git/r?path=/src&version=GBmain", "https://dev.azure.com/o/p/_git/r")]
    [InlineData("https://o.visualstudio.com/p/_git/r", "https://dev.azure.com/o/p/_git/r")]
    [InlineData("https://o.visualstudio.com/DefaultCollection/p/_git/My%20Repo", "https://dev.azure.com/o/p/_git/My%20Repo")]
    [InlineData("https://dev.azure.com/o/My%20Project/_git/My%20Repo/", "https://dev.azure.com/o/My%20Project/_git/My%20Repo")]
    public void Azure_devops_urls(string input, string stored)
    {
        var (url, kind, error) = RepositoryUrls.Normalize(input);
        Assert.Null(error);
        Assert.Equal(stored, url);
        Assert.Equal(RepositoryKind.AzureDevOps, kind);
    }

    [Theory]
    [InlineData("https://dev.azure.com/o/p")]
    [InlineData("https://o.visualstudio.com/p/_wiki/x")]
    public void Azure_devops_urls_without_a_git_repository_are_refused(string input) =>
        Assert.Contains("_git", RepositoryUrls.Normalize(input).Error);

    [Fact]
    public void Other_hosts_are_unsupported_unless_a_host_type_is_given()
    {
        var (url, kind, error) = RepositoryUrls.Normalize("https://git.example.com/g/p");
        Assert.Null(error);
        Assert.Equal("https://git.example.com/g/p", url);
        Assert.Equal(RepositoryKind.Unsupported, kind);
    }

    [Theory]
    [InlineData("https://git.example.com/g/p.git", "https://git.example.com/g/p")]
    [InlineData("https://git.example.com/g/sub/p/-/blob/main/a.cs", "https://git.example.com/g/sub/p")]
    public void Self_hosted_gitlab(string input, string stored)
    {
        var (url, kind, error) = RepositoryUrls.Normalize(input, "GitLab");
        Assert.Null(error);
        Assert.Equal(stored, url);
        Assert.Equal(RepositoryKind.GitLab, kind);
    }

    [Theory]
    [InlineData("https://ghe.example.com/o/r/tree/x", "https://ghe.example.com/o/r")]
    [InlineData("https://ghe.example.com/o/r.git", "https://ghe.example.com/o/r")]
    public void GitHub_enterprise(string input, string stored)
    {
        var (url, kind, error) = RepositoryUrls.Normalize(input, "GitHubEnterprise");
        Assert.Null(error);
        Assert.Equal(stored, url);
        Assert.Equal(RepositoryKind.GitHubEnterprise, kind);
    }

    [Theory]
    [InlineData("http://git.example.com/g/p", "GitLab")]
    [InlineData("http://ghe.example.com/o/r", "GitHubEnterprise")]
    public void Self_hosted_addresses_must_use_https(string input, string host) =>
        Assert.Contains("HTTPS", RepositoryUrls.Normalize(input, host).Error);

    [Fact]
    public void An_unknown_host_type_is_refused() =>
        Assert.Contains("GitLab or GitHubEnterprise", RepositoryUrls.Normalize("https://git.example.com/g/p", "Bitbucket").Error);

    [Fact]
    public void GitHub_urls_are_unchanged()
    {
        var (url, kind, _) = RepositoryUrls.Normalize("git@github.com:acme/shop.git");
        Assert.Equal("https://github.com/acme/shop", url);
        Assert.Equal(RepositoryKind.GitHub, kind);
    }
}
