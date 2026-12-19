using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using HauntOps.Domain;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace HauntOps.Tests;

/// <summary>Approvals and the audit trail. Jira and Slack are the fake HTTP handler; nothing reaches a real provider.</summary>
[Collection("postgres")]
public class ApprovalTests(PostgresFixture fixture)
{
    private const string SlackWebhook = "https://hooks.slack.com/services/TESTONLY/TESTONLY/notarealwebhook000000"; // test value only

    private static async Task<(Guid ProjectId, Guid IncidentId)> IncidentAsync(HttpClient client)
    {
        var p = await client.PostAsJsonAsync("/api/v1/projects", new { name = "Approval project" });
        var projectId = (await p.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var i = await client.PostAsJsonAsync("/api/v1/incidents", new { projectId, title = "Checkout errors (test data)", description = "test", severity = "High" });
        return (projectId, (await i.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid());
    }

    private static async Task<JsonElement> ProposeAsync(HttpClient client, Guid incidentId, string actionType)
    {
        var r = await client.PostAsJsonAsync($"/api/v1/incidents/{incidentId}/approvals", new { actionType, reason = "Tell the on-call channel (test)" });
        Assert.Equal(HttpStatusCode.Created, r.StatusCode);
        return await r.Content.ReadFromJsonAsync<JsonElement>();
    }

    [Fact]
    public async Task Without_an_integration_an_approved_action_is_not_executed_and_says_so()
    {
        var (owner, _) = await fixture.CreateSignedInClientAsync();
        var (projectId, incidentId) = await IncidentAsync(owner);
        var approval = await ProposeAsync(owner, incidentId, "slack.notify");
        Assert.Equal("Pending", approval.GetProperty("status").GetString());
        Assert.Equal("Slack (not configured)", approval.GetProperty("destination").GetString());
        Assert.Contains("No HauntOps report exists", approval.GetProperty("payload").GetProperty("text").GetString());

        fixture.Http.Respond(_ => throw new InvalidOperationException("nothing may be sent"));
        var id = approval.GetProperty("id").GetGuid();
        var approved = await (await owner.PostAsJsonAsync($"/api/v1/approvals/{id}/approve", new { note = "ok" })).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("NotExecuted", approved.GetProperty("status").GetString());
        Assert.StartsWith("not executed: integration not configured", approved.GetProperty("executionResult").GetString());
        Assert.Empty(fixture.Http.Requests);

        var audit = await owner.GetFromJsonAsync<JsonElement>($"/api/v1/projects/{projectId}/audit");
        // Newest first; the project and incident created for this test are recorded before the approval.
        Assert.Equal(["action.not_executed", "approval.approved", "approval.requested", "incident.created", "project.created"],
            audit.EnumerateArray().Select(a => a.GetProperty("action").GetString()).ToArray());
    }

    [Fact]
    public async Task An_approved_slack_message_is_sent_once_with_the_previewed_text()
    {
        var (owner, _) = await fixture.CreateSignedInClientAsync();
        var (projectId, incidentId) = await IncidentAsync(owner);
        Assert.Equal(HttpStatusCode.OK, (await owner.PutAsJsonAsync($"/api/v1/projects/{projectId}/integrations/slack",
            new { secret = SlackWebhook, channelLabel = "#incidents" })).StatusCode);
        var approval = await ProposeAsync(owner, incidentId, "slack.notify");
        Assert.Equal("Slack #incidents", approval.GetProperty("destination").GetString());
        var previewed = approval.GetProperty("payload").GetProperty("text").GetString();

        fixture.Http.Respond(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("ok") });
        var id = approval.GetProperty("id").GetGuid();
        var approve = owner.PostAsync($"/api/v1/approvals/{id}/approve", null);
        var second = owner.PostAsync($"/api/v1/approvals/{id}/approve", null);
        var results = await Task.WhenAll(approve, second);
        Assert.Single(results, r => r.StatusCode == HttpStatusCode.OK);
        Assert.Single(results, r => r.StatusCode == HttpStatusCode.Conflict);

        var call = Assert.Single(fixture.Http.Requests);
        Assert.Equal(SlackWebhook, call.RequestUri!.ToString());
        var sent = JsonDocument.Parse(fixture.Http.Bodies.Single()!).RootElement.GetProperty("text").GetString();
        Assert.Equal(previewed, sent);
        var stored = await owner.GetFromJsonAsync<JsonElement>($"/api/v1/incidents/{incidentId}/approvals");
        Assert.Equal("Executed", stored[0].GetProperty("status").GetString());
    }

    [Fact]
    public async Task An_approved_jira_issue_records_its_link_and_a_failure_is_reported_as_a_failure()
    {
        var (owner, _) = await fixture.CreateSignedInClientAsync();
        var (projectId, incidentId) = await IncidentAsync(owner);
        await owner.PutAsJsonAsync($"/api/v1/projects/{projectId}/integrations/jira",
            new { secret = "test-jira-token-not-real-0000000000", siteUrl = "https://example-site.atlassian.net", email = "ops@example.test", projectKey = "OPS" });

        var first = await ProposeAsync(owner, incidentId, "jira.create_issue");
        Assert.Equal("Checkout errors (test data)", first.GetProperty("payload").GetProperty("summary").GetString());
        fixture.Http.Respond(_ => new HttpResponseMessage(HttpStatusCode.Created)
        {
            Content = new StringContent("""{"id":"10001","key":"OPS-7","self":"https://example-site.atlassian.net/rest/api/3/issue/10001"}""", Encoding.UTF8, "application/json")
        });
        var done = await (await owner.PostAsync($"/api/v1/approvals/{first.GetProperty("id").GetGuid()}/approve", null)).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Executed", done.GetProperty("status").GetString());
        Assert.Equal("https://example-site.atlassian.net/browse/OPS-7", done.GetProperty("externalUrl").GetString());
        var call = Assert.Single(fixture.Http.Requests);
        Assert.Equal("https://example-site.atlassian.net/rest/api/3/issue", call.RequestUri!.ToString());
        var fields = JsonDocument.Parse(fixture.Http.Bodies.Single()!).RootElement.GetProperty("fields");
        Assert.Equal("OPS", fields.GetProperty("project").GetProperty("key").GetString());
        Assert.Equal("doc", fields.GetProperty("description").GetProperty("type").GetString());

        var second = await ProposeAsync(owner, incidentId, "jira.create_issue");
        fixture.Http.Respond(_ => new HttpResponseMessage(HttpStatusCode.BadRequest)
        {
            Content = new StringContent("""{"errorMessages":[],"errors":{"issuetype":"Specify a valid issue type"}}""", Encoding.UTF8, "application/json")
        });
        var failed = await (await owner.PostAsync($"/api/v1/approvals/{second.GetProperty("id").GetGuid()}/approve", null)).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("ExecutionFailed", failed.GetProperty("status").GetString());
        Assert.Contains("issuetype: Specify a valid issue type", failed.GetProperty("executionResult").GetString());
        Assert.Equal(JsonValueKind.Null, failed.GetProperty("externalUrl").ValueKind);
    }

    [Fact]
    public async Task Rejecting_needs_a_reason_and_members_cannot_decide()
    {
        var (owner, _) = await fixture.CreateSignedInClientAsync();
        var (member, memberId) = await fixture.CreateSignedInClientAsync();
        var (stranger, _) = await fixture.CreateSignedInClientAsync();
        var (projectId, incidentId) = await IncidentAsync(owner);
        await using (var db = fixture.CreateDbContext())
        {
            db.ProjectMembers.Add(new ProjectMember { ProjectId = projectId, UserId = memberId, Role = ProjectRole.Member });
            await db.SaveChangesAsync();
        }
        // Members may propose; only owners decide.
        var approval = await ProposeAsync(member, incidentId, "slack.notify");
        var id = approval.GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.Conflict, (await member.PostAsJsonAsync($"/api/v1/incidents/{incidentId}/approvals", new { actionType = "slack.notify" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await member.PostAsync($"/api/v1/approvals/{id}/approve", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await member.GetAsync($"/api/v1/projects/{projectId}/audit")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.PostAsync($"/api/v1/approvals/{id}/approve", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.GetAsync($"/api/v1/incidents/{incidentId}/approvals")).StatusCode);
        Assert.Empty((await stranger.GetFromJsonAsync<JsonElement>("/api/v1/approvals")).EnumerateArray());

        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PostAsJsonAsync($"/api/v1/approvals/{id}/reject", new { note = "" })).StatusCode);
        var rejected = await (await owner.PostAsJsonAsync($"/api/v1/approvals/{id}/reject", new { note = "Not needed (test)" })).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Rejected", rejected.GetProperty("status").GetString());
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsync($"/api/v1/approvals/{id}/approve", null)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PostAsJsonAsync($"/api/v1/incidents/{incidentId}/approvals", new { actionType = "shell.run" })).StatusCode);
    }

    [Theory]
    [InlineData("slack")]
    [InlineData("jira")]
    public async Task An_action_is_not_sent_when_the_destination_changed_after_it_was_proposed(string kind)
    {
        var (owner, _) = await fixture.CreateSignedInClientAsync();
        var (projectId, incidentId) = await IncidentAsync(owner);
        async Task SetUpAsync(string where) => Assert.Equal(HttpStatusCode.OK, (await owner.PutAsJsonAsync(
            $"/api/v1/projects/{projectId}/integrations/{kind}",
            kind == "slack"
                ? (object)new { secret = SlackWebhook + where, channelLabel = "#incidents" } // the same label, another webhook
                : new { secret = "test-jira-token-not-real-0000000000", siteUrl = "https://example-site.atlassian.net", email = "ops@example.test", projectKey = where })).StatusCode);

        await SetUpAsync("OPS");
        var approval = await ProposeAsync(owner, incidentId, kind == "slack" ? "slack.notify" : "jira.create_issue");
        await SetUpAsync("OTHER");
        fixture.Http.Respond(_ => throw new InvalidOperationException("nothing may be sent"));

        var approved = await (await owner.PostAsync($"/api/v1/approvals/{approval.GetProperty("id").GetGuid()}/approve", null)).Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal("NotExecuted", approved.GetProperty("status").GetString());
        Assert.Contains("Propose it again", approved.GetProperty("executionResult").GetString());
        Assert.Empty(fixture.Http.Requests);
    }

    [Fact]
    public async Task The_same_action_proposed_at_once_is_only_waiting_once()
    {
        var (owner, _) = await fixture.CreateSignedInClientAsync();
        var (_, incidentId) = await IncidentAsync(owner);

        var results = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ =>
            owner.PostAsJsonAsync($"/api/v1/incidents/{incidentId}/approvals", new { actionType = "slack.notify" })));

        Assert.Single(results, r => r.StatusCode == HttpStatusCode.Created);
        Assert.Equal(3, results.Count(r => r.StatusCode == HttpStatusCode.Conflict));
        // The database refuses a second one too, which is what holds when requests really do overlap.
        await using var db = fixture.CreateDbContext();
        var first = await db.Approvals.AsNoTracking().SingleAsync(a => a.IncidentId == incidentId);
        first.Id = Guid.NewGuid();
        db.Approvals.Add(first);
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
    }

    [Fact]
    public async Task Audit_entries_cannot_be_changed_or_deleted()
    {
        var (owner, _) = await fixture.CreateSignedInClientAsync();
        var (_, incidentId) = await IncidentAsync(owner);
        await ProposeAsync(owner, incidentId, "slack.notify");
        await using var db = fixture.CreateDbContext();
        var entry = await db.AuditEvents.OrderByDescending(a => a.Id).FirstAsync();
        var update = await Assert.ThrowsAsync<PostgresException>(() =>
            db.Database.ExecuteSqlAsync($"UPDATE audit_events SET action = 'tampered' WHERE id = {entry.Id}"));
        Assert.Contains("append-only", update.MessageText);
        await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlAsync($"DELETE FROM audit_events WHERE id = {entry.Id}"));
        Assert.Equal("approval.requested", (await db.AuditEvents.AsNoTracking().SingleAsync(a => a.Id == entry.Id)).Action);
    }
}
