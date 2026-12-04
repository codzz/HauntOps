using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HauntOps.Domain;

namespace HauntOps.Tests;

[Collection("postgres")]
public class TestRunTests(PostgresFixture fixture)
{
    private static async Task<(Guid ProjectId, Guid InvestigationId)> InvestigationAsync(HttpClient client)
    {
        var project = await client.PostAsJsonAsync("/api/v1/projects", new { name = "Test run project" });
        var projectId = (await project.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var incident = await client.PostAsJsonAsync("/api/v1/incidents",
            new { projectId, title = "Test run incident", description = "test", severity = "High" });
        var incidentId = (await incident.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var started = await client.PostAsync($"/api/v1/incidents/{incidentId}/investigate", null);
        return (projectId, (await started.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid());
    }

    private async Task AddRunAsync(Guid projectId, Guid investigationId, string role, TestRunStatus status)
    {
        await using var db = fixture.CreateDbContext();
        db.TestRuns.Add(new TestRun
        {
            Id = Guid.NewGuid(), ProjectId = projectId, InvestigationId = investigationId, CommitSha = new string('a', 40), Role = role,
            Runner = "pytest", Target = "", Status = status, ExitCode = status == TestRunStatus.Passed ? 0 : 1, DurationMs = 1200,
            Passed = 1, Failed = status == TestRunStatus.Failed ? 2 : 0, Skipped = 0, Total = 3,
            FailedTests = """["tests/test_x.py::test_y"]""", OutputTail = "2 failed, 1 passed (test data)", Limitations = "[]",
            Origin = DataOrigin.Demo, CreatedAt = DateTimeOffset.UtcNow
        });
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task Test_runs_are_listed_for_the_investigation_in_order()
    {
        var (client, _) = await fixture.CreateSignedInClientAsync();
        var (projectId, investigationId) = await InvestigationAsync(client);
        await AddRunAsync(projectId, investigationId, "suspect", TestRunStatus.Failed);
        await AddRunAsync(projectId, investigationId, "parent", TestRunStatus.Passed);

        var runs = await client.GetFromJsonAsync<JsonElement>($"/api/v1/investigations/{investigationId}/test-runs");
        Assert.Equal(["suspect", "parent"], runs.EnumerateArray().Select(r => r.GetProperty("role").GetString()).ToArray());
        var first = runs[0];
        Assert.Equal("Failed", first.GetProperty("status").GetString());
        Assert.Equal("tests/test_x.py::test_y", first.GetProperty("failedTests")[0].GetString());
        Assert.Equal("Demo", first.GetProperty("origin").GetString());
    }

    [Fact]
    public async Task Test_runs_of_another_users_investigation_are_not_found()
    {
        var (alice, _) = await fixture.CreateSignedInClientAsync();
        var (bob, _) = await fixture.CreateSignedInClientAsync();
        var (projectId, investigationId) = await InvestigationAsync(alice);
        await AddRunAsync(projectId, investigationId, "suspect", TestRunStatus.Failed);

        Assert.Equal(HttpStatusCode.NotFound, (await bob.GetAsync($"/api/v1/investigations/{investigationId}/test-runs")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await bob.GetAsync($"/api/v1/investigations/{Guid.NewGuid()}/test-runs")).StatusCode);
    }
}
