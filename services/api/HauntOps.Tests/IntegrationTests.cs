using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using HauntOps.Domain;
using HauntOps.Infrastructure.Security;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;

namespace HauntOps.Tests;

[Collection("postgres")]
public class IntegrationTests(PostgresFixture fixture)
{
    // Test values only. Not valid anywhere, and without real provider prefixes so secret scanners ignore them.
    private const string GitHubToken = "test-token-not-real-000000000000000000000001";
    private const string JiraToken = "test-jira-token-not-real-0000000000";
    private const string SlackWebhook = "https://hooks.slack.com/services/TESTONLY/TESTONLY/notarealwebhook000000";

    private static async Task<Guid> ProjectAsync(HttpClient client, string? repositoryUrl = "https://github.com/example-org/example-repo")
    {
        var r = await client.PostAsJsonAsync("/api/v1/projects", new { name = "Integration project", repositoryUrl });
        return (await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    [Fact]
    public void Secrets_round_trip_and_are_bound_to_their_row()
    {
        var protector = SecretProtector.FromConfiguration(PostgresFixture.EncryptionKey);
        var cipher = protector.Protect("s3cret-value", "integration:a:GitHub");
        Assert.StartsWith("v1:", cipher);
        Assert.DoesNotContain("s3cret", cipher);
        Assert.Equal("s3cret-value", protector.Unprotect(cipher, "integration:a:GitHub"));
        Assert.ThrowsAny<System.Security.Cryptography.CryptographicException>(() => protector.Unprotect(cipher, "integration:b:GitHub"));
        var other = SecretProtector.FromConfiguration(Convert.ToBase64String(new byte[32]));
        Assert.ThrowsAny<System.Security.Cryptography.CryptographicException>(() => other.Unprotect(cipher, "integration:a:GitHub"));
        Assert.Throws<InvalidOperationException>(() => SecretProtector.FromConfiguration("too-short"));
        Assert.False(SecretProtector.FromConfiguration("CHANGE_ME_generate_with_openssl_rand_base64_32").IsConfigured);
    }

    [Fact]
    public void The_shared_test_vector_decrypts_so_the_api_and_worker_formats_match()
    {
        using var vector = JsonDocument.Parse(File.ReadAllText(LogsAndEvidenceTests.RepoFile("testdata", "secret-protector-v1.json")));
        var root = vector.RootElement;
        var protector = SecretProtector.FromConfiguration(root.GetProperty("key").GetString());
        Assert.Equal(root.GetProperty("plaintext").GetString(),
            protector.Unprotect(root.GetProperty("protected").GetString()!, root.GetProperty("associatedData").GetString()!));
    }

    [Fact]
    public async Task Saving_a_credential_stores_ciphertext_and_returns_only_a_hint()
    {
        var (client, _) = await fixture.CreateSignedInClientAsync();
        var projectId = await ProjectAsync(client);
        var saved = await client.PutAsJsonAsync($"/api/v1/projects/{projectId}/integrations/github", new { secret = GitHubToken });
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var body = await saved.Content.ReadAsStringAsync();
        Assert.DoesNotContain(GitHubToken, body);
        Assert.Contains("••••0001", body);
        Assert.Contains("example-org/example-repo", body);

        await using var db = fixture.CreateDbContext();
        var row = await db.Integrations.SingleAsync(i => i.ProjectId == projectId);
        Assert.DoesNotContain(GitHubToken, row.SecretCiphertext);
        Assert.Equal(IntegrationStatus.NotTested, row.Status);

        var list = await client.GetStringAsync($"/api/v1/projects/{projectId}/integrations");
        Assert.DoesNotContain(GitHubToken, list);
        Assert.Contains("\"credentialStorageAvailable\":true", list);
    }

    [Fact]
    public async Task GitHub_test_reports_what_the_provider_answered()
    {
        var (client, _) = await fixture.CreateSignedInClientAsync();
        var projectId = await ProjectAsync(client);
        await client.PutAsJsonAsync($"/api/v1/projects/{projectId}/integrations/github", new { secret = GitHubToken });

        fixture.Http.Respond(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""{"full_name":"example-org/example-repo","private":true,"permissions":{"admin":false,"push":true,"pull":true}}""",
                Encoding.UTF8, "application/json")
        });
        var ok = await (await client.PostAsync($"/api/v1/projects/{projectId}/integrations/github/test", null)).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Connected", ok.GetProperty("status").GetString());
        Assert.Contains("private repository", ok.GetProperty("lastCheckResult").GetString());
        Assert.Contains("read-only token is enough", ok.GetProperty("lastCheckResult").GetString());
        var call = Assert.Single(fixture.Http.Requests);
        Assert.Equal("https://api.github.com/repos/example-org/example-repo", call.RequestUri!.ToString());
        Assert.Equal(HttpMethod.Get, call.Method);
        Assert.Equal(GitHubToken, call.Headers.Authorization!.Parameter);

        fixture.Http.Respond(_ => new HttpResponseMessage(HttpStatusCode.Unauthorized));
        var failed = await (await client.PostAsync($"/api/v1/projects/{projectId}/integrations/github/test", null)).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Failed", failed.GetProperty("status").GetString());
        Assert.Contains("HTTP 401", failed.GetProperty("lastCheckResult").GetString());

        fixture.Http.Respond(_ => throw new HttpRequestException("network down (test)"));
        var down = await (await client.PostAsync($"/api/v1/projects/{projectId}/integrations/github/test", null)).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Failed", down.GetProperty("status").GetString());
        Assert.Contains("Could not reach", down.GetProperty("lastCheckResult").GetString());
    }

    [Fact]
    public async Task A_jira_token_never_follows_the_integration_to_another_site()
    {
        var (client, _) = await fixture.CreateSignedInClientAsync();
        var projectId = await ProjectAsync(client);
        Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync($"/api/v1/projects/{projectId}/integrations/jira",
            new { secret = JiraToken, siteUrl = "https://example-site.atlassian.net", email = "ops@example.test", projectKey = "OPS" })).StatusCode);

        // Another Atlassian site with the saved token kept: the token must be entered again.
        var moved = await client.PutAsJsonAsync($"/api/v1/projects/{projectId}/integrations/jira",
            new { siteUrl = "https://someone-else.atlassian.net", email = "ops@example.test", projectKey = "OPS" });
        Assert.Equal(HttpStatusCode.BadRequest, moved.StatusCode);
        Assert.Contains("secret", await moved.Content.ReadAsStringAsync());
        // The same site with another project key keeps the token.
        Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync($"/api/v1/projects/{projectId}/integrations/jira",
            new { siteUrl = "https://example-site.atlassian.net", email = "ops@example.test", projectKey = "OPS2" })).StatusCode);
        // Another site with a new token is fine.
        Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync($"/api/v1/projects/{projectId}/integrations/jira",
            new { secret = JiraToken + "x", siteUrl = "https://someone-else.atlassian.net", email = "ops@example.test", projectKey = "OPS" })).StatusCode);
    }

    [Fact]
    public async Task Jira_and_Slack_are_validated_and_slack_is_not_called()
    {
        var (client, _) = await fixture.CreateSignedInClientAsync();
        var projectId = await ProjectAsync(client);

        var badSite = await client.PutAsJsonAsync($"/api/v1/projects/{projectId}/integrations/jira",
            new { secret = JiraToken, siteUrl = "https://internal.example.test", email = "ops@example.test", projectKey = "OPS" });
        Assert.Equal(HttpStatusCode.BadRequest, badSite.StatusCode); // only Atlassian Cloud hosts: no requests to arbitrary servers

        Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync($"/api/v1/projects/{projectId}/integrations/jira",
            new { secret = JiraToken, siteUrl = "https://example-site.atlassian.net", email = "ops@example.test", projectKey = "OPS" })).StatusCode);
        fixture.Http.Respond(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") });
        var jira = await (await client.PostAsync($"/api/v1/projects/{projectId}/integrations/jira/test", null)).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Connected", jira.GetProperty("status").GetString());
        Assert.Equal("https://example-site.atlassian.net/rest/api/3/project/OPS", Assert.Single(fixture.Http.Requests).RequestUri!.ToString());

        Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync($"/api/v1/projects/{projectId}/integrations/slack",
            new { secret = "https://evil.example.test/hook" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync($"/api/v1/projects/{projectId}/integrations/slack",
            new { secret = SlackWebhook, channelLabel = "#incidents" })).StatusCode);
        fixture.Http.Respond(_ => throw new InvalidOperationException("Slack must not be called by a test"));
        var slack = await (await client.PostAsync($"/api/v1/projects/{projectId}/integrations/slack/test", null)).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("NotTested", slack.GetProperty("status").GetString());
        Assert.StartsWith("Not tested", slack.GetProperty("lastCheckResult").GetString());
        Assert.Empty(fixture.Http.Requests);
    }

    [Fact]
    public async Task GitHub_needs_a_github_repository_on_the_project()
    {
        var (client, _) = await fixture.CreateSignedInClientAsync();
        var projectId = await ProjectAsync(client, repositoryUrl: null);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync($"/api/v1/projects/{projectId}/integrations/github", new { secret = GitHubToken })).StatusCode);
    }

    [Fact]
    public async Task Only_owners_manage_integrations_and_other_users_see_nothing()
    {
        var (owner, _) = await fixture.CreateSignedInClientAsync();
        var (member, memberId) = await fixture.CreateSignedInClientAsync();
        var (stranger, _) = await fixture.CreateSignedInClientAsync();
        var projectId = await ProjectAsync(owner);
        await using (var db = fixture.CreateDbContext())
        {
            db.ProjectMembers.Add(new ProjectMember { ProjectId = projectId, UserId = memberId, Role = ProjectRole.Member });
            await db.SaveChangesAsync();
        }
        await owner.PutAsJsonAsync($"/api/v1/projects/{projectId}/integrations/github", new { secret = GitHubToken });

        Assert.Equal(HttpStatusCode.OK, (await member.GetAsync($"/api/v1/projects/{projectId}/integrations")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await member.PutAsJsonAsync($"/api/v1/projects/{projectId}/integrations/github", new { secret = GitHubToken })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await member.PostAsync($"/api/v1/projects/{projectId}/integrations/github/test", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await member.DeleteAsync($"/api/v1/projects/{projectId}/integrations/github")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.GetAsync($"/api/v1/projects/{projectId}/integrations")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.PostAsync($"/api/v1/projects/{projectId}/integrations/github/test", null)).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await owner.DeleteAsync($"/api/v1/projects/{projectId}/integrations/github")).StatusCode);
        await using var check = fixture.CreateDbContext();
        Assert.False(await check.Integrations.AnyAsync(i => i.ProjectId == projectId));
    }

    [Fact]
    public async Task Without_an_encryption_key_credentials_are_refused()
    {
        using var noKey = fixture.WithWebHostBuilder(b => b.UseSetting("HAUNTOPS_ENCRYPTION_KEY", ""));
        var client = noKey.CreateClient();
        var email = $"nokey-{Guid.NewGuid():N}@example.test";
        await using (var db = fixture.CreateDbContext())
        {
            var user = new User { Id = Guid.NewGuid(), Email = email, DisplayName = "No key", Origin = DataOrigin.Demo, CreatedAt = DateTimeOffset.UtcNow };
            user.PasswordHash = new Microsoft.AspNetCore.Identity.PasswordHasher<User>().HashPassword(user, PostgresFixture.TestPassword);
            db.Users.Add(user);
            await db.SaveChangesAsync();
        }
        (await client.PostAsJsonAsync("/api/v1/auth/login", new { email, password = PostgresFixture.TestPassword })).EnsureSuccessStatusCode();
        var projectId = await ProjectAsync(client);
        var response = await client.PutAsJsonAsync($"/api/v1/projects/{projectId}/integrations/github", new { secret = GitHubToken });
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Contains("HAUNTOPS_ENCRYPTION_KEY", await response.Content.ReadAsStringAsync());
    }
}
