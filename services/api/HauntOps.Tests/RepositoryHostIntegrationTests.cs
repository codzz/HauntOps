using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace HauntOps.Tests;

/// <summary>Credentials and connection tests for GitLab, Azure DevOps and GitHub Enterprise. Test data only; providers are faked.</summary>
[Collection("postgres")]
public class RepositoryHostIntegrationTests(PostgresFixture fixture)
{
    private const string GitLabToken = "glpat-test-not-real-0000000000";
    private const string AzurePat = "azurepat0test0not0real0000000000000000000000000000";

    private static async Task<Guid> ProjectAsync(HttpClient client, string url, string? host = null)
    {
        var r = await client.PostAsJsonAsync("/api/v1/projects", new { name = "Hosts", repositoryUrl = url, repositoryHost = host });
        Assert.Equal(HttpStatusCode.Created, r.StatusCode);
        return (await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static async Task<JsonElement> TestAsync(HttpClient client, Guid projectId, string kind) =>
        await (await client.PostAsync($"/api/v1/projects/{projectId}/integrations/{kind}/test", null)).Content.ReadFromJsonAsync<JsonElement>();

    [Fact]
    public async Task A_gitlab_token_is_tested_and_write_scopes_are_warned_about()
    {
        var (client, _) = await fixture.CreateSignedInClientAsync();
        var projectId = await ProjectAsync(client, "https://gitlab.com/acme/sub/shop");
        Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync($"/api/v1/projects/{projectId}/integrations/gitlab", new { secret = GitLabToken })).StatusCode);

        fixture.Http.Respond(r => r.RequestUri!.AbsolutePath.EndsWith("/personal_access_tokens/self")
            ? Json("""{"scopes":["read_repository","api"]}""")
            : Json("""{"path_with_namespace":"acme/sub/shop","visibility":"private"}"""));
        var ok = await TestAsync(client, projectId, "gitlab");
        Assert.Equal("Connected", ok.GetProperty("status").GetString());
        Assert.Contains("can also write", ok.GetProperty("lastCheckResult").GetString());
        var project = fixture.Http.Requests.First();
        Assert.Equal("https://gitlab.com/api/v4/projects/acme%2Fsub%2Fshop", project.RequestUri!.AbsoluteUri);
        Assert.Equal(GitLabToken, project.Headers.GetValues("PRIVATE-TOKEN").Single());
    }

    [Fact]
    public async Task A_wrong_gitlab_token_fails_with_the_reason()
    {
        var (client, _) = await fixture.CreateSignedInClientAsync();
        var projectId = await ProjectAsync(client, "https://gitlab.com/acme/shop");
        await client.PutAsJsonAsync($"/api/v1/projects/{projectId}/integrations/gitlab", new { secret = GitLabToken });
        fixture.Http.Respond(_ => new HttpResponseMessage(HttpStatusCode.Unauthorized));
        var failed = await TestAsync(client, projectId, "gitlab");
        Assert.Equal("Failed", failed.GetProperty("status").GetString());
        Assert.Contains("GitLab refused the token", failed.GetProperty("lastCheckResult").GetString());
    }

    [Fact]
    public async Task An_azure_devops_pat_is_tested()
    {
        var (client, _) = await fixture.CreateSignedInClientAsync();
        var projectId = await ProjectAsync(client, "https://dev.azure.com/acme/My%20Project/_git/web");
        Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync($"/api/v1/projects/{projectId}/integrations/azuredevops", new { secret = AzurePat })).StatusCode);
        fixture.Http.Respond(_ => Json("""{"name":"web","project":{"name":"My Project"}}"""));
        var ok = await TestAsync(client, projectId, "azuredevops");
        Assert.Equal("Connected", ok.GetProperty("status").GetString());
        Assert.Contains("Code (Read)", ok.GetProperty("lastCheckResult").GetString());
        var call = Assert.Single(fixture.Http.Requests);
        Assert.Equal("https://dev.azure.com/acme/My%20Project/_apis/git/repositories/web?api-version=7.1", call.RequestUri!.AbsoluteUri);
        Assert.Equal("Basic", call.Headers.Authorization!.Scheme);
        Assert.Equal(":" + AzurePat, Encoding.UTF8.GetString(Convert.FromBase64String(call.Headers.Authorization.Parameter!)));

        fixture.Http.Respond(_ => new HttpResponseMessage(HttpStatusCode.NonAuthoritativeInformation) { Content = new StringContent("<html>sign in</html>") });
        var failed = await TestAsync(client, projectId, "azuredevops");
        Assert.Contains("sign-in page", failed.GetProperty("lastCheckResult").GetString());
    }

    [Fact]
    public async Task GitHub_enterprise_is_tested_against_its_own_api()
    {
        var (client, _) = await fixture.CreateSignedInClientAsync();
        var projectId = await ProjectAsync(client, "https://8.8.8.8/acme/shop", "GitHubEnterprise");
        var saved = await client.PutAsJsonAsync($"/api/v1/projects/{projectId}/integrations/github", new { secret = "ghp_test_not_real_000000000000000000000000" });
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        fixture.Http.Respond(_ => Json("""{"private":true,"permissions":{"push":false}}"""));
        var ok = await TestAsync(client, projectId, "github");
        Assert.Equal("Connected", ok.GetProperty("status").GetString());
        Assert.Equal("https://8.8.8.8/api/v3/repos/acme/shop", Assert.Single(fixture.Http.Requests).RequestUri!.AbsoluteUri);

        // An explicit API address must pass the same checks as the repository address.
        var refused = await client.PutAsJsonAsync($"/api/v1/projects/{projectId}/integrations/github", new { apiBase = "https://127.0.0.1/api/v3" });
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Contains("apiBase", await refused.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task A_github_enterprise_token_never_follows_an_api_address_on_another_host()
    {
        var (client, _) = await fixture.CreateSignedInClientAsync();
        var projectId = await ProjectAsync(client, "https://8.8.8.8/acme/shop", "GitHubEnterprise");
        Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync($"/api/v1/projects/{projectId}/integrations/github",
            new { secret = "ghp_test_not_real_000000000000000000000000" })).StatusCode);

        // Another public host, with the saved token kept: refused, so the token is never sent there.
        var moved = await client.PutAsJsonAsync($"/api/v1/projects/{projectId}/integrations/github", new { apiBase = "https://8.8.4.4/api/v3" });
        Assert.Equal(HttpStatusCode.BadRequest, moved.StatusCode);
        Assert.Contains("apiBase", await moved.Content.ReadAsStringAsync());
        // Even with a new token: the API address belongs to the repository's server.
        var withToken = await client.PutAsJsonAsync($"/api/v1/projects/{projectId}/integrations/github",
            new { apiBase = "https://8.8.4.4/api/v3", secret = "ghp_test_not_real_111111111111111111111111" });
        Assert.Equal(HttpStatusCode.BadRequest, withToken.StatusCode);
        // The repository's own host is fine.
        Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync($"/api/v1/projects/{projectId}/integrations/github",
            new { apiBase = "https://8.8.8.8/custom/api/v3" })).StatusCode);
    }

    [Fact]
    public async Task GitHub_enterprise_cloud_may_use_its_api_subdomain()
    {
        // GitHub Enterprise Cloud with data residency serves the API at api.<host>, not on the repository's host.
        var (client, _) = await fixture.CreateSignedInClientAsync();
        var projectId = await ProjectAsync(client, "https://acme.ghe.com/acme/shop", "GitHubEnterprise");
        var saved = await client.PutAsJsonAsync($"/api/v1/projects/{projectId}/integrations/github",
            new { secret = "ghp_test_not_real_000000000000000000000000", apiBase = "https://api.acme.ghe.com" });
        Assert.DoesNotContain("must be on the repository's server", await saved.Content.ReadAsStringAsync());
        var other = await client.PutAsJsonAsync($"/api/v1/projects/{projectId}/integrations/github",
            new { secret = "ghp_test_not_real_000000000000000000000000", apiBase = "https://api.attacker.example" });
        Assert.Contains("must be on the repository's server", await other.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task A_host_integration_needs_a_repository_of_that_host()
    {
        var (client, _) = await fixture.CreateSignedInClientAsync();
        var projectId = await ProjectAsync(client, "https://github.com/acme/shop");
        var r = await client.PutAsJsonAsync($"/api/v1/projects/{projectId}/integrations/gitlab", new { secret = GitLabToken });
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Contains("GitLab repository", await r.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task The_token_never_appears_in_results_or_audit()
    {
        var (client, _) = await fixture.CreateSignedInClientAsync();
        var projectId = await ProjectAsync(client, "https://gitlab.com/acme/shop");
        await client.PutAsJsonAsync($"/api/v1/projects/{projectId}/integrations/gitlab", new { secret = GitLabToken });
        fixture.Http.Respond(_ => Json("""{"scopes":["read_repository"]}"""));
        var result = await TestAsync(client, projectId, "gitlab");
        Assert.DoesNotContain(GitLabToken, result.ToString());
        await using var db = fixture.CreateDbContext();
        var audit = await db.AuditEvents.Where(a => a.ProjectId == projectId).Select(a => a.Details).ToListAsync();
        Assert.DoesNotContain(audit, d => d.Contains(GitLabToken));
        Assert.DoesNotContain(GitLabToken, (await db.Integrations.SingleAsync(i => i.ProjectId == projectId)).SecretCiphertext);
    }

    [Fact]
    public async Task Changing_the_repository_keeps_credentials_of_the_same_host_and_drops_the_others()
    {
        var (client, _) = await fixture.CreateSignedInClientAsync();
        var projectId = await ProjectAsync(client, "https://8.8.8.8/acme/shop", "GitHubEnterprise");
        await client.PutAsJsonAsync($"/api/v1/projects/{projectId}/integrations/github", new { secret = "ghp_test_not_real_000000000000000000000000" });

        // Another repository on GitHub Enterprise: the GitHub credential stays and follows the new repository.
        await client.PatchAsJsonAsync($"/api/v1/projects/{projectId}", new { repositoryUrl = "https://8.8.8.8/acme/web", repositoryHost = "GitHubEnterprise" });
        await using (var db = fixture.CreateDbContext())
            Assert.Contains("acme/web", (await db.Integrations.SingleAsync(i => i.ProjectId == projectId)).Config);

        // Moving to GitLab drops the GitHub credential; a GitLab one follows a move within GitLab and is dropped on leaving it.
        await client.PatchAsJsonAsync($"/api/v1/projects/{projectId}", new { repositoryUrl = "https://gitlab.com/acme/shop" });
        await client.PutAsJsonAsync($"/api/v1/projects/{projectId}/integrations/gitlab", new { secret = GitLabToken });
        await client.PatchAsJsonAsync($"/api/v1/projects/{projectId}", new { repositoryUrl = "https://gitlab.com/acme/other" });
        await using (var db = fixture.CreateDbContext())
        {
            var row = await db.Integrations.SingleAsync(i => i.ProjectId == projectId);
            Assert.Equal(HauntOps.Domain.IntegrationKind.GitLab, row.Kind);
            Assert.Contains("acme/other", row.Config);
        }
        await client.PatchAsJsonAsync($"/api/v1/projects/{projectId}", new { repositoryUrl = "https://dev.azure.com/acme/p/_git/r" });
        await using (var db = fixture.CreateDbContext())
            Assert.False(await db.Integrations.AnyAsync(i => i.ProjectId == projectId));
    }

    [Theory]
    [InlineData("https://github.com/acme/shop", null, "github", "https://8.8.8.8/acme/shop", "GitHubEnterprise")]
    [InlineData("https://8.8.8.8/acme/shop", "GitHubEnterprise", "github", "https://8.8.4.4/acme/shop", "GitHubEnterprise")]
    [InlineData("https://8.8.8.8/acme/shop", "GitHubEnterprise", "github", "https://github.com/acme/shop", null)]
    [InlineData("https://gitlab.com/acme/shop", null, "gitlab", "https://8.8.8.8/acme/shop", "GitLab")]
    [InlineData("https://8.8.8.8/acme/shop", "GitLab", "gitlab", "https://8.8.8.8:8443/acme/shop", "GitLab")]
    public async Task A_token_never_follows_the_repository_to_another_server(string from, string? fromHost, string kind, string to, string? toHost)
    {
        var (client, _) = await fixture.CreateSignedInClientAsync();
        var projectId = await ProjectAsync(client, from, fromHost);
        Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync($"/api/v1/projects/{projectId}/integrations/{kind}",
            new { secret = kind == "gitlab" ? GitLabToken : "ghp_test_not_real_000000000000000000000000" })).StatusCode);

        var moved = await client.PatchAsJsonAsync($"/api/v1/projects/{projectId}", new { repositoryUrl = to, repositoryHost = toHost });
        Assert.Equal(HttpStatusCode.OK, moved.StatusCode);
        await using var db = fixture.CreateDbContext();
        Assert.False(await db.Integrations.AnyAsync(i => i.ProjectId == projectId), "the token must not follow the repository to another server");
        var audit = await db.AuditEvents.Where(a => a.ProjectId == projectId && a.Action == "project.updated").Select(a => a.Details).ToListAsync();
        Assert.Contains(audit, d => d.Contains("removedIntegrations"));
    }

    [Theory]
    [InlineData("gitlab", "GitLab")]
    [InlineData("github", "GitHubEnterprise")]
    public async Task The_connection_test_checks_the_address_again_and_never_calls_a_private_one(string kind, string host)
    {
        var (client, _) = await fixture.CreateSignedInClientAsync();
        var projectId = await ProjectAsync(client, "https://8.8.8.8/acme/shop", host);
        await client.PutAsJsonAsync($"/api/v1/projects/{projectId}/integrations/{kind}",
            new { secret = kind == "gitlab" ? GitLabToken : "ghp_test_not_real_000000000000000000000000" });
        // As if the address now resolved somewhere private (DNS changed after it was saved).
        await using (var db = fixture.CreateDbContext())
            await db.Projects.Where(p => p.Id == projectId).ExecuteUpdateAsync(s => s.SetProperty(p => p.RepositoryUrl, "https://127.0.0.1/acme/shop"));

        fixture.Http.Respond(_ => Json("""{"scopes":["read_repository"]}"""));
        var result = await TestAsync(client, projectId, kind);
        Assert.Equal("Failed", result.GetProperty("status").GetString());
        Assert.Contains("HAUNTOPS_ALLOW_PRIVATE_HOSTS", result.GetProperty("lastCheckResult").GetString());
        Assert.Empty(fixture.Http.Requests);
    }

    [Fact]
    public async Task A_self_hosted_gitlab_that_answers_scopes_with_a_web_page_still_gets_a_result()
    {
        var (client, _) = await fixture.CreateSignedInClientAsync();
        var projectId = await ProjectAsync(client, "https://8.8.8.8/acme/shop", "GitLab");
        await client.PutAsJsonAsync($"/api/v1/projects/{projectId}/integrations/gitlab", new { secret = GitLabToken });
        fixture.Http.Respond(r => r.RequestUri!.AbsolutePath.EndsWith("/personal_access_tokens/self")
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<html>single sign-on</html>", Encoding.UTF8, "text/html") }
            : Json("""{"path_with_namespace":"acme/shop"}"""));
        var response = await client.PostAsync($"/api/v1/projects/{projectId}/integrations/gitlab/test", null);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var result = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Connected", result.GetProperty("status").GetString());
        Assert.Contains("did not say which scopes", result.GetProperty("lastCheckResult").GetString());
    }
}
