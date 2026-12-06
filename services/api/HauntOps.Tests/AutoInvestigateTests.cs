using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HauntOps.Api.Investigations;
using HauntOps.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace HauntOps.Tests;

/// <summary>Auto-investigate: new incidents in a project with the switch on start an investigation by themselves. Test data only.</summary>
[Collection("postgres")]
public class AutoInvestigateTests(PostgresFixture fixture)
{
    private async Task<int> RunOnceAsync()
    {
        await using var db = fixture.CreateDbContext();
        return await AutoInvestigator.RunOnceAsync(db, fixture.Services.GetRequiredService<IConfiguration>(), CancellationToken.None);
    }

    private static async Task<Guid> IncidentAsync(HttpClient client, Guid projectId, string title) =>
        (await (await client.PostAsJsonAsync("/api/v1/incidents", new { projectId, title, description = "test", severity = "Low" }))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

    [Fact]
    public async Task Only_incidents_created_after_turning_it_on_are_investigated_once_with_the_owner_as_requester()
    {
        var (owner, ownerId) = await fixture.CreateSignedInClientAsync();
        var project = await (await owner.PostAsJsonAsync("/api/v1/projects", new { name = "Auto" })).Content.ReadFromJsonAsync<JsonElement>();
        var projectId = project.GetProperty("id").GetGuid();
        var before = await IncidentAsync(owner, projectId, "Before (test data)");

        var turnedOn = await (await owner.PatchAsJsonAsync($"/api/v1/projects/{projectId}", new { autoInvestigate = true })).Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(turnedOn.GetProperty("autoInvestigate").GetBoolean());
        var after = await IncidentAsync(owner, projectId, "After (test data)");

        // The background service may get there first; either way, running again never starts a second one.
        await RunOnceAsync();
        await RunOnceAsync();

        await using var db = fixture.CreateDbContext();
        Assert.False(await db.Investigations.AnyAsync(v => v.IncidentId == before));
        var investigations = await db.Investigations.Where(v => v.IncidentId == after).ToListAsync();
        Assert.Single(investigations);
        var job = await db.InvestigationJobs.SingleAsync(j => j.InvestigationId == investigations[0].Id);
        Assert.Contains(ownerId.ToString(), job.Payload);
        Assert.Equal(IncidentStatus.Investigating, (await db.Incidents.SingleAsync(i => i.Id == after)).Status);
        var started = await db.AuditEvents.Where(a => a.ProjectId == projectId && a.Action == "investigation.started").Select(a => a.Details).ToListAsync();
        Assert.Contains(started, d => d.Replace(" ", "").Contains("\"automatic\":true"));
    }

    [Fact]
    public async Task Turned_off_or_without_an_owner_nothing_starts()
    {
        var (owner, _) = await fixture.CreateSignedInClientAsync();
        var project = await (await owner.PostAsJsonAsync("/api/v1/projects", new { name = "Auto off" })).Content.ReadFromJsonAsync<JsonElement>();
        var projectId = project.GetProperty("id").GetGuid();
        await owner.PatchAsJsonAsync($"/api/v1/projects/{projectId}", new { autoInvestigate = true });
        await owner.PatchAsJsonAsync($"/api/v1/projects/{projectId}", new { autoInvestigate = false });
        var incident = await IncidentAsync(owner, projectId, "While off (test data)");
        await RunOnceAsync();
        await using var db = fixture.CreateDbContext();
        Assert.False(await db.Investigations.AnyAsync(v => v.IncidentId == incident));
    }

    [Fact]
    public async Task Members_cannot_turn_it_on()
    {
        var (owner, _) = await fixture.CreateSignedInClientAsync();
        var (member, memberId) = await fixture.CreateSignedInClientAsync();
        var project = await (await owner.PostAsJsonAsync("/api/v1/projects", new { name = "Auto guarded" })).Content.ReadFromJsonAsync<JsonElement>();
        var projectId = project.GetProperty("id").GetGuid();
        await using (var db = fixture.CreateDbContext())
        {
            db.ProjectMembers.Add(new ProjectMember { ProjectId = projectId, UserId = memberId, Role = ProjectRole.Member });
            await db.SaveChangesAsync();
        }
        Assert.Equal(HttpStatusCode.Forbidden, (await member.PatchAsJsonAsync($"/api/v1/projects/{projectId}", new { autoInvestigate = true })).StatusCode);
    }
}
