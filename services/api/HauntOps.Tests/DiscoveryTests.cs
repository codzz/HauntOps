using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HauntOps.Domain;
using Microsoft.EntityFrameworkCore;

namespace HauntOps.Tests;

[Collection("postgres")]
public class DiscoveryTests(PostgresFixture fixture)
{
    private static async Task<JsonElement> CreateProjectAsync(HttpClient client, string? repositoryUrl)
    {
        var r = await client.PostAsJsonAsync("/api/v1/projects", new { name = "discovery project", repositoryUrl });
        Assert.Equal(HttpStatusCode.Created, r.StatusCode);
        return await r.Content.ReadFromJsonAsync<JsonElement>();
    }

    [Fact]
    public async Task Repository_kind_is_derived_from_the_url()
    {
        var (client, _) = await fixture.CreateSignedInClientAsync();
        Assert.Equal("GitHub", (await CreateProjectAsync(client, "https://github.com/example/repo")).GetProperty("repositoryKind").GetString());
        Assert.Equal("Unsupported", (await CreateProjectAsync(client, "https://git.example.test/repo")).GetProperty("repositoryKind").GetString());
        var none = await CreateProjectAsync(client, null);
        Assert.Equal("None", none.GetProperty("repositoryKind").GetString());
        Assert.Empty(none.GetProperty("languages").EnumerateArray());
    }

    [Fact]
    public async Task Discovery_needs_a_repository()
    {
        var (client, _) = await fixture.CreateSignedInClientAsync();
        var id = (await CreateProjectAsync(client, null)).GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsync($"/api/v1/projects/{id}/discover", null)).StatusCode);
    }

    [Fact]
    public async Task Queueing_twice_returns_the_active_record_and_results_show_as_project_languages()
    {
        var (client, _) = await fixture.CreateSignedInClientAsync();
        var id = (await CreateProjectAsync(client, "https://github.com/example/repo")).GetProperty("id").GetGuid();

        Assert.Equal(HttpStatusCode.NoContent, (await client.GetAsync($"/api/v1/projects/{id}/discovery")).StatusCode);

        var first = await client.PostAsync($"/api/v1/projects/{id}/discover", null);
        Assert.Equal(HttpStatusCode.Accepted, first.StatusCode);
        var firstId = (await first.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var second = await client.PostAsync($"/api/v1/projects/{id}/discover", null);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.Equal(firstId, (await second.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid());

        // Simulate the worker completing the record (the worker's own tests cover the real processing).
        await using (var db = fixture.CreateDbContext())
        {
            var record = await db.ProjectDiscoveryRecords.SingleAsync(d => d.Id == firstId);
            record.Status = DiscoveryStatus.Completed;
            record.CompletedAt = DateTimeOffset.UtcNow;
            record.CommitSha = "abc123";
            record.Result = """{"languages":[{"name":"TestLang","files":3,"percent":100}]}""";
            await db.SaveChangesAsync();
        }

        var latest = await client.GetFromJsonAsync<JsonElement>($"/api/v1/projects/{id}/discovery");
        Assert.Equal("Completed", latest.GetProperty("status").GetString());
        Assert.Equal("TestLang", latest.GetProperty("result").GetProperty("languages")[0].GetProperty("name").GetString());

        var project = await client.GetFromJsonAsync<JsonElement>($"/api/v1/projects/{id}");
        Assert.Equal(["TestLang"], project.GetProperty("languages").EnumerateArray().Select(l => l.GetString()).ToArray());

        // A new run can be queued once the previous one finished.
        Assert.Equal(HttpStatusCode.Accepted, (await client.PostAsync($"/api/v1/projects/{id}/discover", null)).StatusCode);
    }

    [Fact]
    public async Task Discovery_of_another_users_project_is_not_found()
    {
        var (alice, _) = await fixture.CreateSignedInClientAsync();
        var (bob, _) = await fixture.CreateSignedInClientAsync();
        var id = (await CreateProjectAsync(alice, "https://github.com/example/repo")).GetProperty("id").GetGuid();

        Assert.Equal(HttpStatusCode.NotFound, (await bob.PostAsync($"/api/v1/projects/{id}/discover", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await bob.GetAsync($"/api/v1/projects/{id}/discovery")).StatusCode);
    }
}
