using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HauntOps.Api.Investigations;
using HauntOps.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace HauntOps.Tests;

/// <summary>What happens to assignments, automatic investigations and service edits when people leave or are disabled. Test data only.</summary>
[Collection("postgres")]
public class MembershipEdgeTests(PostgresFixture fixture)
{
    private async Task<(HttpClient Owner, Guid OwnerId, HttpClient Member, Guid MemberId, Guid ProjectId)> ProjectWithMemberAsync(string name)
    {
        var (owner, ownerId) = await fixture.CreateSignedInClientAsync();
        var (member, memberId) = await fixture.CreateSignedInClientAsync();
        var project = await (await owner.PostAsJsonAsync("/api/v1/projects", new { name })).Content.ReadFromJsonAsync<JsonElement>();
        var projectId = project.GetProperty("id").GetGuid();
        await using var db = fixture.CreateDbContext();
        db.ProjectMembers.Add(new ProjectMember { ProjectId = projectId, UserId = memberId, Role = ProjectRole.Member });
        await db.SaveChangesAsync();
        return (owner, ownerId, member, memberId, projectId);
    }

    private static async Task<Guid> IncidentAsync(HttpClient client, Guid projectId, string title) =>
        (await (await client.PostAsJsonAsync("/api/v1/incidents", new { projectId, title, description = "test", severity = "Low" }))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

    [Fact]
    public async Task Removing_a_member_unassigns_their_incidents_and_records_it()
    {
        var (owner, _, _, memberId, projectId) = await ProjectWithMemberAsync("Leavers");
        var incident = await IncidentAsync(owner, projectId, "Assigned to a leaver (test data)");
        await owner.PatchAsJsonAsync($"/api/v1/incidents/{incident}", new { assigneeId = memberId });

        Assert.Equal(HttpStatusCode.NoContent, (await owner.DeleteAsync($"/api/v1/projects/{projectId}/members/{memberId}")).StatusCode);

        var after = await owner.GetFromJsonAsync<JsonElement>($"/api/v1/incidents/{incident}");
        Assert.Equal(JsonValueKind.Null, after.GetProperty("assigneeId").ValueKind);
        var history = await owner.GetFromJsonAsync<JsonElement>($"/api/v1/incidents/{incident}/history");
        Assert.Equal(2, history.EnumerateArray().Count(e => e.GetProperty("type").GetString() == "incident.assigned"));
    }

    [Fact]
    public async Task Disabled_accounts_cannot_be_assigned()
    {
        var (owner, _, _, memberId, projectId) = await ProjectWithMemberAsync("Disabled assignee");
        var incident = await IncidentAsync(owner, projectId, "Assign a disabled account (test data)");
        await using (var db = fixture.CreateDbContext())
        {
            await db.Users.Where(u => u.Id == memberId).ExecuteUpdateAsync(s => s.SetProperty(u => u.IsDisabled, true));
        }
        var r = await owner.PatchAsJsonAsync($"/api/v1/incidents/{incident}", new { assigneeId = memberId });
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Contains("assigneeId", await r.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Auto_investigate_stops_while_the_owner_who_turned_it_on_is_disabled()
    {
        var (owner, ownerId, _, _, projectId) = await ProjectWithMemberAsync("Auto disabled owner");
        await owner.PatchAsJsonAsync($"/api/v1/projects/{projectId}", new { autoInvestigate = true });
        await using (var db = fixture.CreateDbContext())
        {
            await db.Users.Where(u => u.Id == ownerId).ExecuteUpdateAsync(s => s.SetProperty(u => u.IsDisabled, true));
            var incident = new Incident
            {
                Id = Guid.NewGuid(), ProjectId = projectId, Title = "After the owner was disabled (test data)", Description = "test",
                Severity = IncidentSeverity.Low, Status = IncidentStatus.Open, Source = "manual", CreatedAt = DateTimeOffset.UtcNow
            };
            db.Incidents.Add(incident);
            await db.SaveChangesAsync();

            await using var run = fixture.CreateDbContext();
            await AutoInvestigator.RunOnceAsync(run, fixture.Services.GetRequiredService<IConfiguration>(), CancellationToken.None);
            Assert.False(await db.Investigations.AnyAsync(v => v.IncidentId == incident.Id));
        }
    }

    [Fact]
    public async Task Auto_investigate_is_switched_off_when_its_owner_stops_being_an_owner()
    {
        var (owner, ownerId, member, memberId, projectId) = await ProjectWithMemberAsync("Auto hand-over");
        // The member becomes an owner, turns auto-investigate on, and is then made a member again.
        Assert.Equal(HttpStatusCode.OK, (await owner.PatchAsJsonAsync($"/api/v1/projects/{projectId}/members/{memberId}", new { role = "Owner" })).StatusCode);
        Assert.True((await (await member.PatchAsJsonAsync($"/api/v1/projects/{projectId}", new { autoInvestigate = true }))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("autoInvestigate").GetBoolean());
        await owner.PatchAsJsonAsync($"/api/v1/projects/{projectId}/members/{memberId}", new { role = "Member" });
        Assert.False((await owner.GetFromJsonAsync<JsonElement>($"/api/v1/projects/{projectId}")).GetProperty("autoInvestigate").GetBoolean());

        // Turned on by the remaining owner, it stays on when someone else leaves, and goes off when that owner leaves.
        await owner.PatchAsJsonAsync($"/api/v1/projects/{projectId}", new { autoInvestigate = true });
        await owner.DeleteAsync($"/api/v1/projects/{projectId}/members/{memberId}");
        Assert.True((await owner.GetFromJsonAsync<JsonElement>($"/api/v1/projects/{projectId}")).GetProperty("autoInvestigate").GetBoolean());
        await using var db = fixture.CreateDbContext();
        Assert.Equal(ownerId, (await db.Projects.SingleAsync(p => p.Id == projectId)).AutoInvestigateBy);
    }

    [Fact]
    public async Task A_renamed_service_keeps_its_old_names_until_another_service_takes_one()
    {
        var (owner, _, _, _, projectId) = await ProjectWithMemberAsync("Renames");
        var created = await (await owner.PostAsJsonAsync($"/api/v1/projects/{projectId}/services", new { name = "billing" })).Content.ReadFromJsonAsync<JsonElement>();
        var url = $"/api/v1/projects/{projectId}/services/{created.GetProperty("id").GetGuid()}";
        static string[] Previous(JsonElement s) => s.GetProperty("previousNames").EnumerateArray().Select(n => n.GetString()!).ToArray();

        await owner.PatchAsJsonAsync(url, new { name = "payments" });
        var twice = await (await owner.PatchAsJsonAsync(url, new { name = "checkout" })).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(["billing", "payments"], Previous(twice));
        // Going back to an old name removes it from the list; the name it leaves is added.
        var back = await (await owner.PatchAsJsonAsync(url, new { name = "billing" })).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(["payments", "checkout"], Previous(back));
        // A new service named like an old name takes it over.
        await owner.PostAsJsonAsync($"/api/v1/projects/{projectId}/services", new { name = "payments" });
        var list = await owner.GetFromJsonAsync<JsonElement>($"/api/v1/projects/{projectId}/services");
        Assert.Equal(["checkout"], Previous(list.EnumerateArray().Single(s => s.GetProperty("name").GetString() == "billing")));
    }

    [Fact]
    public async Task Accuracy_for_a_project_the_caller_cannot_see_is_not_found()
    {
        var (owner, _, _, _, projectId) = await ProjectWithMemberAsync("Accuracy scope");
        var (stranger, _) = await fixture.CreateSignedInClientAsync();
        Assert.Equal(HttpStatusCode.OK, (await owner.GetAsync($"/api/v1/insights/accuracy?projectId={projectId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.GetAsync($"/api/v1/insights/accuracy?projectId={projectId}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await stranger.GetAsync("/api/v1/insights/accuracy")).StatusCode);
    }

    [Fact]
    public async Task Only_owners_of_the_project_edit_its_services()
    {
        var (owner, _, member, _, projectId) = await ProjectWithMemberAsync("Service guard");
        var (stranger, _) = await fixture.CreateSignedInClientAsync();
        var service = await (await owner.PostAsJsonAsync($"/api/v1/projects/{projectId}/services", new { name = "billing" })).Content.ReadFromJsonAsync<JsonElement>();
        var url = $"/api/v1/projects/{projectId}/services/{service.GetProperty("id").GetGuid()}";
        Assert.Equal(HttpStatusCode.Forbidden, (await member.PatchAsJsonAsync(url, new { name = "renamed" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.PatchAsJsonAsync(url, new { name = "renamed" })).StatusCode);

        // A service id from another project is not found through this project's URL.
        var (other, _) = await fixture.CreateSignedInClientAsync();
        var otherProject = await (await other.PostAsJsonAsync("/api/v1/projects", new { name = "Other" })).Content.ReadFromJsonAsync<JsonElement>();
        var otherService = await (await other.PostAsJsonAsync($"/api/v1/projects/{otherProject.GetProperty("id").GetGuid()}/services", new { name = "orders" }))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(HttpStatusCode.NotFound,
            (await owner.PatchAsJsonAsync($"/api/v1/projects/{projectId}/services/{otherService.GetProperty("id").GetGuid()}", new { name = "taken" })).StatusCode);
    }
}
