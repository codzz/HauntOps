using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace HauntOps.Tests;

/// <summary>Saving and testing GitHub Actions, GitLab CI, Azure Pipelines and Jenkins. Test data only; the providers are faked.</summary>
[Collection("postgres")]
public class DeploymentIntegrationTests(PostgresFixture fixture)
{
    private static async Task<Guid> ProjectAsync(HttpClient client, string? url = null, string? host = null)
    {
        var r = await client.PostAsJsonAsync("/api/v1/projects", new { name = "CI/CD", repositoryUrl = url, repositoryHost = host });
        Assert.Equal(HttpStatusCode.Created, r.StatusCode);
        return (await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private const string Jenkins = "https://8.8.8.8:8443";

    private static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static Task<HttpResponseMessage> SaveAsync(HttpClient client, Guid projectId, string kind, object body) =>
        client.PutAsJsonAsync($"/api/v1/projects/{projectId}/integrations/{kind}", body);

    private static async Task<JsonElement> TestAsync(HttpClient client, Guid projectId, string kind)
    {
        var response = await client.PostAsync($"/api/v1/projects/{projectId}/integrations/{kind}/test", null);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static async Task<string> ErrorsAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        return await response.Content.ReadAsStringAsync();
    }

    [Fact]
    public async Task Github_actions_needs_a_github_repository_and_takes_no_credential_of_its_own()
    {
        var (client, _) = await fixture.CreateSignedInClientAsync();
        var gitlab = await ProjectAsync(client, "https://gitlab.com/acme/shop");
        Assert.Contains("repository", await ErrorsAsync(await SaveAsync(client, gitlab, "githubactions", new { settings = new { pipelines = Array.Empty<string>() } })));

        var github = await ProjectAsync(client, "https://github.com/acme/shop");
        Assert.Contains("secret", await ErrorsAsync(await SaveAsync(client, github, "githubactions", new { secret = "ghp_x", settings = new { } })));
        Assert.Contains("pipelines", await ErrorsAsync(await SaveAsync(client, github, "githubactions",
            new { settings = new { pipelines = Enumerable.Range(0, 21).Select(i => $"wf{i}").ToArray() } })));
        var saved = await SaveAsync(client, github, "githubactions", new { settings = new { pipelines = new[] { " Deploy ", "release.yml" } } });
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var pipelines = (await saved.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("config").GetProperty("pipelines");
        Assert.Equal(["Deploy", "release.yml"], pipelines.EnumerateArray().Select(p => p.GetString()).ToArray());
    }

    [Fact]
    public async Task Github_actions_is_tested_anonymously_or_with_the_saved_github_token()
    {
        var (client, _) = await fixture.CreateSignedInClientAsync();
        var projectId = await ProjectAsync(client, "https://github.com/acme/shop");
        await SaveAsync(client, projectId, "githubactions", new { settings = new { } });
        fixture.Http.Respond(_ => Json("""{"total_count":12,"workflow_runs":[]}"""));
        var ok = await TestAsync(client, projectId, "githubactions");
        Assert.Equal("Connected", ok.GetProperty("status").GetString());
        var anonymous = Assert.Single(fixture.Http.Requests);
        Assert.EndsWith("/repos/acme/shop/actions/runs?per_page=1", anonymous.RequestUri!.AbsoluteUri);
        Assert.Null(anonymous.Headers.Authorization);

        await SaveAsync(client, projectId, "github", new { secret = "ghp_test_not_real_000000000000000000000000" });
        fixture.Http.Respond(_ => Json("""{"total_count":12,"workflow_runs":[]}"""));
        await TestAsync(client, projectId, "githubactions");
        Assert.Equal("Bearer ghp_test_not_real_000000000000000000000000", Assert.Single(fixture.Http.Requests).Headers.Authorization!.ToString());

        fixture.Http.Respond(_ => new HttpResponseMessage(HttpStatusCode.NotFound));
        var failed = await TestAsync(client, projectId, "githubactions");
        Assert.Contains("Actions: read", failed.GetProperty("lastCheckResult").GetString());
    }

    [Fact]
    public async Task Gitlab_ci_and_azure_pipelines_use_their_hosts_tokens()
    {
        var (client, _) = await fixture.CreateSignedInClientAsync();
        var gitlab = await ProjectAsync(client, "https://gitlab.com/acme/sub/shop");
        await SaveAsync(client, gitlab, "gitlab", new { secret = "glpat-test-not-real-0000000000" });
        Assert.Equal(HttpStatusCode.OK, (await SaveAsync(client, gitlab, "gitlabci", new { settings = new { pipelines = new[] { "main" } } })).StatusCode);
        fixture.Http.Respond(_ => Json("[]"));
        Assert.Equal("Connected", (await TestAsync(client, gitlab, "gitlabci")).GetProperty("status").GetString());
        var call = Assert.Single(fixture.Http.Requests);
        Assert.Equal("https://gitlab.com/api/v4/projects/acme%2Fsub%2Fshop/pipelines?per_page=1", call.RequestUri!.AbsoluteUri);
        Assert.Equal("glpat-test-not-real-0000000000", call.Headers.GetValues("PRIVATE-TOKEN").Single());

        var azure = await ProjectAsync(client, "https://dev.azure.com/acme/My%20Project/_git/web");
        await SaveAsync(client, azure, "azuredevops", new { secret = "azurepat0test0not0real0000000000000000000000000000" });
        Assert.Equal(HttpStatusCode.OK, (await SaveAsync(client, azure, "azurepipelines", new { settings = new { } })).StatusCode);
        fixture.Http.Respond(_ => Json("""{"count":0,"value":[]}"""));
        Assert.Equal("Connected", (await TestAsync(client, azure, "azurepipelines")).GetProperty("status").GetString());
        var builds = Assert.Single(fixture.Http.Requests);
        Assert.Equal("https://dev.azure.com/acme/My%20Project/_apis/build/builds?$top=1&api-version=7.1", builds.RequestUri!.AbsoluteUri);
        Assert.Equal("Basic", builds.Headers.Authorization!.Scheme);
    }

    [Fact]
    public async Task Jenkins_needs_jobs_encodes_folders_and_reports_a_sign_in_page()
    {
        var (client, _) = await fixture.CreateSignedInClientAsync();
        var projectId = await ProjectAsync(client);
        Assert.Contains("jobs", await ErrorsAsync(await SaveAsync(client, projectId, "jenkins", new { settings = new { baseUrl = Jenkins, auth = "none" } })));
        Assert.Contains("jobs", await ErrorsAsync(await SaveAsync(client, projectId, "jenkins",
            new { settings = new { baseUrl = Jenkins, auth = "none", jobs = new[] { "team/../admin" } } })));
        Assert.Contains("user:token", await ErrorsAsync(await SaveAsync(client, projectId, "jenkins",
            new { secret = "nocolon", settings = new { baseUrl = Jenkins, auth = "basic", jobs = new[] { "deploy" } } })));
        Assert.Contains("HAUNTOPS_ALLOW_PRIVATE_HOSTS", await ErrorsAsync(await SaveAsync(client, projectId, "jenkins",
            new { settings = new { baseUrl = "https://192.168.1.10", auth = "none", jobs = new[] { "deploy" } } })));

        Assert.Equal(HttpStatusCode.OK, (await SaveAsync(client, projectId, "jenkins",
            new { secret = "ci-bot:11aa22bb33", settings = new { baseUrl = Jenkins, auth = "basic", jobs = new[] { "team/api deploy" } } })).StatusCode);
        fixture.Http.Respond(_ => Json("""{"name":"api deploy"}"""));
        Assert.Equal("Connected", (await TestAsync(client, projectId, "jenkins")).GetProperty("status").GetString());
        var call = Assert.Single(fixture.Http.Requests);
        Assert.Equal(Jenkins + "/job/team/job/api%20deploy/api/json?tree=name", call.RequestUri!.AbsoluteUri);
        Assert.Equal("Basic", call.Headers.Authorization!.Scheme);

        fixture.Http.Respond(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<html>login</html>", Encoding.UTF8, "text/html") });
        Assert.Contains("not the Jenkins API", (await TestAsync(client, projectId, "jenkins")).GetProperty("lastCheckResult").GetString());

        // The saved credential does not follow Jenkins to another server.
        Assert.Contains("server address changed", await ErrorsAsync(await SaveAsync(client, projectId, "jenkins",
            new { settings = new { baseUrl = "https://8.8.4.4", auth = "basic", jobs = new[] { "deploy" } } })));
    }

    [Fact]
    public async Task Moving_the_repository_to_another_host_removes_the_old_hosts_ci_integration()
    {
        var (client, _) = await fixture.CreateSignedInClientAsync();
        var projectId = await ProjectAsync(client, "https://github.com/acme/shop");
        Assert.Equal(HttpStatusCode.OK, (await SaveAsync(client, projectId, "githubactions", new { settings = new { pipelines = new[] { "Deploy" } } })).StatusCode);
        var moved = await client.PatchAsJsonAsync($"/api/v1/projects/{projectId}", new { repositoryUrl = "https://gitlab.com/acme/shop" });
        Assert.Equal(HttpStatusCode.OK, moved.StatusCode);
        await using var db = fixture.CreateDbContext();
        Assert.False(await db.Integrations.AnyAsync(i => i.ProjectId == projectId && i.Kind == HauntOps.Domain.IntegrationKind.GitHubActions));
    }

    [Fact]
    public async Task The_integrations_list_includes_the_four_ci_cd_kinds()
    {
        var (client, _) = await fixture.CreateSignedInClientAsync();
        var projectId = await ProjectAsync(client);
        var list = await client.GetFromJsonAsync<JsonElement>($"/api/v1/projects/{projectId}/integrations");
        var kinds = list.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("kind").GetString()).ToList();
        Assert.Contains("GitHubActions", kinds);
        Assert.Contains("GitLabCi", kinds);
        Assert.Contains("AzurePipelines", kinds);
        Assert.Contains("Jenkins", kinds);
    }
}
