using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

namespace HauntOps.Tests;

/// <summary>Retrying an approved action that failed, and editing services. Test data only; providers are faked.</summary>
[Collection("postgres")]
public class RetryAndServiceEditTests(PostgresFixture fixture)
{
    private static async Task<(Guid ProjectId, Guid IncidentId)> IncidentAsync(HttpClient owner)
    {
        var project = await (await owner.PostAsJsonAsync("/api/v1/projects", new { name = "Retry project" })).Content.ReadFromJsonAsync<JsonElement>();
        var projectId = project.GetProperty("id").GetGuid();
        var incident = await (await owner.PostAsJsonAsync("/api/v1/incidents",
            new { projectId, title = "Retry incident (test data)", description = "test", severity = "High" })).Content.ReadFromJsonAsync<JsonElement>();
        return (projectId, incident.GetProperty("id").GetGuid());
    }

    [Fact]
    public async Task A_failed_jira_action_is_tried_again_with_the_same_payload_and_cannot_run_twice_once_it_worked()
    {
        var (owner, _) = await fixture.CreateSignedInClientAsync();
        var (projectId, incidentId) = await IncidentAsync(owner);
        await owner.PutAsJsonAsync($"/api/v1/projects/{projectId}/integrations/jira",
            new { secret = "test-jira-token-not-real-0000000000", siteUrl = "https://example-site.atlassian.net", email = "ops@example.test", projectKey = "OPS" });
        var proposal = await (await owner.PostAsJsonAsync($"/api/v1/incidents/{incidentId}/approvals",
            new { actionType = "jira.create_issue", reason = "test" })).Content.ReadFromJsonAsync<JsonElement>();
        var id = proposal.GetProperty("id").GetGuid();

        fixture.Http.Respond(_ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        var failed = await (await owner.PostAsync($"/api/v1/approvals/{id}/approve", null)).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("ExecutionFailed", failed.GetProperty("status").GetString());
        var firstBody = fixture.Http.Bodies.Single();

        fixture.Http.Respond(_ => new HttpResponseMessage(HttpStatusCode.Created)
        {
            Content = new StringContent("""{"id":"10002","key":"OPS-8"}""", Encoding.UTF8, "application/json")
        });
        var retried = await (await owner.PostAsync($"/api/v1/approvals/{id}/retry", null)).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Executed", retried.GetProperty("status").GetString());
        Assert.Equal("https://example-site.atlassian.net/browse/OPS-8", retried.GetProperty("externalUrl").GetString());
        Assert.Equal(firstBody, fixture.Http.Bodies.Single());

        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsync($"/api/v1/approvals/{id}/retry", null)).StatusCode);
    }

    [Fact]
    public async Task Members_cannot_retry_actions()
    {
        var (owner, _) = await fixture.CreateSignedInClientAsync();
        var (member, memberId) = await fixture.CreateSignedInClientAsync();
        var (projectId, incidentId) = await IncidentAsync(owner);
        await using (var db = fixture.CreateDbContext())
        {
            db.ProjectMembers.Add(new HauntOps.Domain.ProjectMember { ProjectId = projectId, UserId = memberId, Role = HauntOps.Domain.ProjectRole.Member });
            await db.SaveChangesAsync();
        }
        var proposal = await (await owner.PostAsJsonAsync($"/api/v1/incidents/{incidentId}/approvals",
            new { actionType = "slack.notify", reason = "test" })).Content.ReadFromJsonAsync<JsonElement>();
        await owner.PostAsync($"/api/v1/approvals/{proposal.GetProperty("id").GetGuid()}/approve", null); // not executed: no Slack
        Assert.Equal(HttpStatusCode.Forbidden, (await member.PostAsync($"/api/v1/approvals/{proposal.GetProperty("id").GetGuid()}/retry", null)).StatusCode);
    }

    [Fact]
    public async Task Owners_rename_a_service_and_names_stay_unique()
    {
        var (owner, _) = await fixture.CreateSignedInClientAsync();
        var (projectId, _) = await IncidentAsync(owner);
        var billing = await (await owner.PostAsJsonAsync($"/api/v1/projects/{projectId}/services", new { name = "billing" })).Content.ReadFromJsonAsync<JsonElement>();
        await owner.PostAsJsonAsync($"/api/v1/projects/{projectId}/services", new { name = "orders" });
        var id = billing.GetProperty("id").GetGuid();

        var renamed = await (await owner.PatchAsJsonAsync($"/api/v1/projects/{projectId}/services/{id}", new { name = "payments", language = "C#" }))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("payments", renamed.GetProperty("name").GetString());
        Assert.Equal("C#", renamed.GetProperty("language").GetString());
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PatchAsJsonAsync($"/api/v1/projects/{projectId}/services/{id}", new { name = "orders" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PatchAsJsonAsync($"/api/v1/projects/{projectId}/services/{id}", new { name = " " })).StatusCode);
    }
}
