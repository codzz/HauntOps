using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HauntOps.Domain;
using Microsoft.EntityFrameworkCore;

namespace HauntOps.Tests;

/// <summary>Editing and deleting projects, and repository URLs normalised the same way the worker reads them.</summary>
[Collection("postgres")]
public class ProjectEditTests(PostgresFixture fixture)
{
    private static async Task<JsonElement> CreateAsync(HttpClient client, object body)
    {
        var r = await client.PostAsJsonAsync("/api/v1/projects", body);
        Assert.Equal(HttpStatusCode.Created, r.StatusCode);
        return await r.Content.ReadFromJsonAsync<JsonElement>();
    }

    [Theory]
    [InlineData("https://github.com/acme/shop", "https://github.com/acme/shop")]
    [InlineData("https://github.com/acme/shop.git", "https://github.com/acme/shop")]
    [InlineData("https://github.com/acme/shop/", "https://github.com/acme/shop")]
    [InlineData("https://github.com/acme/shop/tree/main/src", "https://github.com/acme/shop")]
    [InlineData("https://www.github.com/acme/shop", "https://github.com/acme/shop")]
    [InlineData("http://github.com/acme/shop", "https://github.com/acme/shop")]
    [InlineData("git@github.com:acme/shop.git", "https://github.com/acme/shop")]
    [InlineData("  https://github.com/acme/my.repo-1  ", "https://github.com/acme/my.repo-1")]
    public async Task GitHub_repository_urls_are_normalised_to_the_form_the_worker_reads(string input, string stored)
    {
        var (client, _) = await fixture.CreateSignedInClientAsync();
        var project = await CreateAsync(client, new { name = "Normalised", repositoryUrl = input });
        Assert.Equal(stored, project.GetProperty("repositoryUrl").GetString());
        Assert.Equal("GitHub", project.GetProperty("repositoryKind").GetString());
    }

    [Theory]
    [InlineData("https://github.com/acme")]
    [InlineData("https://github.com/")]
    [InlineData("git@github.com:acme")]
    public async Task A_github_url_without_owner_and_repository_is_refused(string input)
    {
        var (client, _) = await fixture.CreateSignedInClientAsync();
        var r = await client.PostAsJsonAsync("/api/v1/projects", new { name = "Bad URL", repositoryUrl = input });
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Contains("repositoryUrl", await r.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Other_hosts_are_stored_as_unsupported()
    {
        var (client, _) = await fixture.CreateSignedInClientAsync();
        var project = await CreateAsync(client, new { name = "Elsewhere", repositoryUrl = "https://git.example.com/acme/shop" });
        Assert.Equal("Unsupported", project.GetProperty("repositoryKind").GetString());
    }

    [Theory]
    [InlineData("https://gitlab.com/acme/shop", null, "GitLab")]
    [InlineData("https://dev.azure.com/acme/shop/_git/web", null, "AzureDevOps")]
    [InlineData("https://8.8.8.8/acme/shop", "GitLab", "GitLab")]
    public async Task Gitlab_azure_devops_and_self_hosted_repositories_are_stored_with_their_kind(string input, string? host, string kind)
    {
        var (client, _) = await fixture.CreateSignedInClientAsync();
        var project = await CreateAsync(client, new { name = "Hosts", repositoryUrl = input, repositoryHost = host });
        Assert.Equal(kind, project.GetProperty("repositoryKind").GetString());

        var edited = await (await client.PatchAsJsonAsync($"/api/v1/projects/{project.GetProperty("id").GetGuid()}",
            new { repositoryUrl = "https://8.8.4.4/acme/web", repositoryHost = "GitHubEnterprise" })).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("GitHubEnterprise", edited.GetProperty("repositoryKind").GetString());
        Assert.Equal("https://8.8.4.4/acme/web", edited.GetProperty("repositoryUrl").GetString());
    }

    [Fact]
    public async Task A_self_hosted_repository_on_a_private_address_is_refused()
    {
        var (client, _) = await fixture.CreateSignedInClientAsync();
        var r = await client.PostAsJsonAsync("/api/v1/projects", new { name = "Private", repositoryUrl = "https://127.0.0.1/g/p", repositoryHost = "GitLab" });
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        var body = await r.Content.ReadAsStringAsync();
        Assert.Contains("repositoryUrl", body);
        Assert.Contains("HAUNTOPS_ALLOW_PRIVATE_HOSTS", body);
    }

    [Fact]
    public async Task An_owner_can_edit_every_project_field_and_the_change_is_audited()
    {
        var (owner, _) = await fixture.CreateSignedInClientAsync();
        var id = (await CreateAsync(owner, new { name = "Before", description = "old", repositoryUrl = "https://github.com/acme/typo" }))
            .GetProperty("id").GetGuid();

        var r = await owner.PatchAsJsonAsync($"/api/v1/projects/{id}",
            new { name = "After", description = "new", repositoryUrl = "https://github.com/acme/shop/tree/dev", defaultBranch = "dev" });
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        var body = await r.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("After", body.GetProperty("name").GetString());
        Assert.Equal("new", body.GetProperty("description").GetString());
        Assert.Equal("https://github.com/acme/shop", body.GetProperty("repositoryUrl").GetString());
        Assert.Equal("dev", body.GetProperty("defaultBranch").GetString());

        await using var db = fixture.CreateDbContext();
        var audit = await db.AuditEvents.Where(a => a.ProjectId == id).Select(a => a.Action).ToListAsync();
        Assert.Contains("project.created", audit);
        Assert.Contains("project.updated", audit);
    }

    [Fact]
    public async Task Fields_left_out_of_an_edit_are_kept_and_an_empty_url_disconnects_the_repository()
    {
        var (owner, _) = await fixture.CreateSignedInClientAsync();
        var id = (await CreateAsync(owner, new { name = "Keep", description = "kept", repositoryUrl = "https://github.com/acme/shop" }))
            .GetProperty("id").GetGuid();

        var renamed = await (await owner.PatchAsJsonAsync($"/api/v1/projects/{id}", new { name = "Renamed" })).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("kept", renamed.GetProperty("description").GetString());
        Assert.Equal("https://github.com/acme/shop", renamed.GetProperty("repositoryUrl").GetString());

        var cleared = await (await owner.PatchAsJsonAsync($"/api/v1/projects/{id}", new { repositoryUrl = "" })).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(JsonValueKind.Null, cleared.GetProperty("repositoryUrl").ValueKind);
        Assert.Equal("None", cleared.GetProperty("repositoryKind").GetString());
    }

    [Fact]
    public async Task Edits_are_validated()
    {
        var (owner, _) = await fixture.CreateSignedInClientAsync();
        var id = (await CreateAsync(owner, new { name = "Valid" })).GetProperty("id").GetGuid();
        var r = await owner.PatchAsJsonAsync($"/api/v1/projects/{id}", new { name = " ", repositoryUrl = "https://github.com/onlyowner" });
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        var text = await r.Content.ReadAsStringAsync();
        Assert.Contains("name", text);
        Assert.Contains("repositoryUrl", text);
    }

    [Fact]
    public async Task Changing_the_repository_updates_the_github_integration_and_asks_for_a_new_test()
    {
        var (owner, _) = await fixture.CreateSignedInClientAsync();
        var id = (await CreateAsync(owner, new { name = "Repo move", repositoryUrl = "https://github.com/acme/old" })).GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.OK, (await owner.PutAsJsonAsync($"/api/v1/projects/{id}/integrations/github",
            new { secret = "github_pat_test_value_1234567890" })).StatusCode);

        await owner.PatchAsJsonAsync($"/api/v1/projects/{id}", new { repositoryUrl = "https://github.com/acme/new" });

        var list = await owner.GetFromJsonAsync<JsonElement>($"/api/v1/projects/{id}/integrations");
        var github = list.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("kind").GetString() == "GitHub");
        Assert.Equal("acme/new", github.GetProperty("config").GetProperty("repository").GetString());
        Assert.Equal("NotTested", github.GetProperty("status").GetString());
    }

    [Fact]
    public async Task Moving_away_from_github_removes_the_github_integration()
    {
        var (owner, _) = await fixture.CreateSignedInClientAsync();
        var id = (await CreateAsync(owner, new { name = "Leave GitHub", repositoryUrl = "https://github.com/acme/old" })).GetProperty("id").GetGuid();
        await owner.PutAsJsonAsync($"/api/v1/projects/{id}/integrations/github", new { secret = "github_pat_test_value_1234567890" });

        await owner.PatchAsJsonAsync($"/api/v1/projects/{id}", new { repositoryUrl = "" });

        var list = await owner.GetFromJsonAsync<JsonElement>($"/api/v1/projects/{id}/integrations");
        var github = list.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("kind").GetString() == "GitHub");
        Assert.False(github.GetProperty("configured").GetBoolean());
    }

    [Fact]
    public async Task Members_cannot_edit_or_delete_and_strangers_get_404()
    {
        var (owner, _) = await fixture.CreateSignedInClientAsync();
        var (member, memberId) = await fixture.CreateSignedInClientAsync();
        var (stranger, _) = await fixture.CreateSignedInClientAsync();
        var id = (await CreateAsync(owner, new { name = "Guarded" })).GetProperty("id").GetGuid();
        await using (var db = fixture.CreateDbContext())
        {
            db.ProjectMembers.Add(new ProjectMember { ProjectId = id, UserId = memberId, Role = ProjectRole.Member });
            await db.SaveChangesAsync();
        }

        Assert.Equal(HttpStatusCode.Forbidden, (await member.PatchAsJsonAsync($"/api/v1/projects/{id}", new { name = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await member.DeleteAsync($"/api/v1/projects/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.PatchAsJsonAsync($"/api/v1/projects/{id}", new { name = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.DeleteAsync($"/api/v1/projects/{id}")).StatusCode);
    }

    [Fact]
    public async Task An_owner_can_delete_a_project_with_everything_in_it_and_the_audit_entry_stays()
    {
        var (owner, _) = await fixture.CreateSignedInClientAsync();
        var id = (await CreateAsync(owner, new { name = "Doomed" })).GetProperty("id").GetGuid();
        var incident = await owner.PostAsJsonAsync("/api/v1/incidents", new { projectId = id, title = "t", description = "d", severity = "Low" });
        Assert.Equal(HttpStatusCode.Created, incident.StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await owner.DeleteAsync($"/api/v1/projects/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await owner.GetAsync($"/api/v1/projects/{id}")).StatusCode);

        await using var db = fixture.CreateDbContext();
        Assert.False(await db.Incidents.AnyAsync(i => i.ProjectId == id));
        Assert.True(await db.AuditEvents.AnyAsync(a => a.ProjectId == id && a.Action == "project.deleted"));
    }
}
