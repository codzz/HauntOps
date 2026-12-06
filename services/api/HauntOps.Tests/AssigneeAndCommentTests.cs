using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HauntOps.Domain;

namespace HauntOps.Tests;

/// <summary>Assigning incidents to project members, and comments on incidents. Test data only.</summary>
[Collection("postgres")]
public class AssigneeAndCommentTests(PostgresFixture fixture)
{
    private async Task<(HttpClient Owner, HttpClient Member, Guid MemberId, Guid ProjectId, Guid IncidentId)> SetupAsync()
    {
        var (owner, _) = await fixture.CreateSignedInClientAsync();
        var (member, memberId) = await fixture.CreateSignedInClientAsync();
        var project = await (await owner.PostAsJsonAsync("/api/v1/projects", new { name = "Assignees" })).Content.ReadFromJsonAsync<JsonElement>();
        var projectId = project.GetProperty("id").GetGuid();
        await using (var db = fixture.CreateDbContext())
        {
            db.ProjectMembers.Add(new ProjectMember { ProjectId = projectId, UserId = memberId, Role = ProjectRole.Member });
            await db.SaveChangesAsync();
        }
        var incident = await (await owner.PostAsJsonAsync("/api/v1/incidents",
            new { projectId, title = "Assign me", description = "test", severity = "Low" })).Content.ReadFromJsonAsync<JsonElement>();
        return (owner, member, memberId, projectId, incident.GetProperty("id").GetGuid());
    }

    [Fact]
    public async Task An_incident_is_assigned_to_a_member_shown_with_its_name_and_recorded_in_the_history()
    {
        var (owner, _, memberId, _, id) = await SetupAsync();
        var assigned = await (await owner.PatchAsJsonAsync($"/api/v1/incidents/{id}", new { assigneeId = memberId })).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(memberId, assigned.GetProperty("assigneeId").GetGuid());
        Assert.Equal("Test User", assigned.GetProperty("assigneeName").GetString());

        var history = await owner.GetFromJsonAsync<JsonElement>($"/api/v1/incidents/{id}/history");
        var entry = history.EnumerateArray().Single(e => e.GetProperty("type").GetString() == "incident.assigned");
        Assert.Equal("Test User", entry.GetProperty("payload").GetProperty("assignedToName").GetString());

        var cleared = await (await owner.PatchAsJsonAsync($"/api/v1/incidents/{id}", new { clearAssignee = true })).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(JsonValueKind.Null, cleared.GetProperty("assigneeId").ValueKind);
    }

    [Fact]
    public async Task Only_project_members_can_be_assigned()
    {
        var (owner, _, _, _, id) = await SetupAsync();
        var (_, outsiderId) = await fixture.CreateSignedInClientAsync();
        var r = await owner.PatchAsJsonAsync($"/api/v1/incidents/{id}", new { assigneeId = outsiderId });
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Contains("assigneeId", await r.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Members_comment_authors_delete_their_own_and_owners_delete_any()
    {
        var (owner, member, _, _, id) = await SetupAsync();
        var (stranger, _) = await fixture.CreateSignedInClientAsync();

        var mine = await (await member.PostAsJsonAsync($"/api/v1/incidents/{id}/comments", new { body = "Rolled back the canary (test data)" }))
            .Content.ReadFromJsonAsync<JsonElement>();
        var theirs = await (await owner.PostAsJsonAsync($"/api/v1/incidents/{id}/comments", new { body = "<script>alert(1)</script> stays text" }))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(HttpStatusCode.BadRequest, (await member.PostAsJsonAsync($"/api/v1/incidents/{id}/comments", new { body = "   " })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.GetAsync($"/api/v1/incidents/{id}/comments")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.PostAsJsonAsync($"/api/v1/incidents/{id}/comments", new { body = "x" })).StatusCode);

        var asMember = await member.GetFromJsonAsync<JsonElement>($"/api/v1/incidents/{id}/comments");
        Assert.Equal(["Rolled back the canary (test data)", "<script>alert(1)</script> stays text"],
            asMember.EnumerateArray().Select(c => c.GetProperty("body").GetString()).ToArray());
        Assert.Equal([true, false], asMember.EnumerateArray().Select(c => c.GetProperty("canDelete").GetBoolean()).ToArray());

        var theirsId = theirs.GetProperty("id").GetGuid();
        var mineId = mine.GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.Forbidden, (await member.DeleteAsync($"/api/v1/incidents/{id}/comments/{theirsId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await member.DeleteAsync($"/api/v1/incidents/{id}/comments/{mineId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await owner.DeleteAsync($"/api/v1/incidents/{id}/comments/{theirsId}")).StatusCode);
        Assert.Empty((await owner.GetFromJsonAsync<JsonElement>($"/api/v1/incidents/{id}/comments")).EnumerateArray());
    }
}
