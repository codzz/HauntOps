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

    private static async Task<Guid> AutoProjectAsync(HttpClient owner, string name, int limit)
    {
        var project = await (await owner.PostAsJsonAsync("/api/v1/projects", new { name })).Content.ReadFromJsonAsync<JsonElement>();
        var id = project.GetProperty("id").GetGuid();
        Assert.Equal(3, project.GetProperty("autoInvestigateLimit").GetInt32());
        var changed = await owner.PatchAsJsonAsync($"/api/v1/projects/{id}", new { autoInvestigate = true, autoInvestigateLimit = limit });
        Assert.Equal(limit, (await changed.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("autoInvestigateLimit").GetInt32());
        return id;
    }

    private async Task<List<Guid>> StartedAsync(Guid projectId)
    {
        await using var db = fixture.CreateDbContext();
        return await db.Investigations.Where(v => v.ProjectId == projectId).Select(v => v.IncidentId).ToListAsync();
    }

    [Fact]
    public async Task Incidents_over_the_limit_wait_for_a_person_and_say_why()
    {
        var (owner, _) = await fixture.CreateSignedInClientAsync();
        var projectId = await AutoProjectAsync(owner, "Auto limit", 2);
        var incidents = new List<Guid>();
        for (var i = 0; i < 4; i++) incidents.Add(await IncidentAsync(owner, projectId, $"Burst {i} (test data)"));

        // Two passes at once, as with two API instances, must not start more than the limit between them.
        await Task.WhenAll(RunOnceAsync(), RunOnceAsync());
        await RunOnceAsync();
        Assert.Equal(incidents.Take(2).Order(), (await StartedAsync(projectId)).Order());

        var waiting = await owner.GetFromJsonAsync<JsonElement>($"/api/v1/incidents/{incidents[3]}");
        Assert.Equal("Open", waiting.GetProperty("status").GetString());
        Assert.Equal(2, waiting.GetProperty("autoInvestigateSkippedAtLimit").GetInt32());
        var first = await owner.GetFromJsonAsync<JsonElement>($"/api/v1/incidents/{incidents[0]}");
        Assert.Equal(JsonValueKind.Null, first.GetProperty("autoInvestigateSkippedAtLimit").ValueKind);
        var history = await owner.GetFromJsonAsync<JsonElement>($"/api/v1/incidents/{incidents[3]}/history");
        var skipped = Assert.Single(history.EnumerateArray(), e => e.GetProperty("type").GetString() == "incident.auto_investigate_skipped");
        Assert.Equal(2, skipped.GetProperty("payload").GetProperty("limit").GetInt32());
        await using var db = fixture.CreateDbContext();
        Assert.Equal(2, await db.AuditEvents.CountAsync(a => a.ProjectId == projectId && a.Action == "investigation.auto_skipped"));

        // A person is never limited.
        Assert.Equal(HttpStatusCode.Accepted, (await owner.PostAsync($"/api/v1/incidents/{incidents[3]}/investigate", null)).StatusCode);
    }

    [Fact]
    public async Task A_finished_investigation_frees_a_place_for_new_incidents_only()
    {
        var (owner, _) = await fixture.CreateSignedInClientAsync();
        var projectId = await AutoProjectAsync(owner, "Auto places", 1);
        var running = await IncidentAsync(owner, projectId, "Running (test data)");
        await RunOnceAsync();
        var skipped = await IncidentAsync(owner, projectId, "Skipped (test data)");
        await RunOnceAsync();
        await using (var db = fixture.CreateDbContext())
            await db.Investigations.Where(v => v.IncidentId == running).ExecuteUpdateAsync(u => u.SetProperty(v => v.Status, InvestigationStatus.Completed));
        await RunOnceAsync();
        Assert.Equal([running], await StartedAsync(projectId));

        var next = await IncidentAsync(owner, projectId, "Next (test data)");
        await RunOnceAsync();
        Assert.Equal(new[] { running, next }.Order(), (await StartedAsync(projectId)).Order());
        Assert.DoesNotContain(skipped, await StartedAsync(projectId));
    }

    [Fact]
    public async Task Investigations_started_by_a_person_use_no_places()
    {
        var (owner, _) = await fixture.CreateSignedInClientAsync();
        var project = await (await owner.PostAsJsonAsync("/api/v1/projects", new { name = "Auto and manual" })).Content.ReadFromJsonAsync<JsonElement>();
        var projectId = project.GetProperty("id").GetGuid();
        var byHand = await IncidentAsync(owner, projectId, "By hand (test data)");
        await owner.PostAsync($"/api/v1/incidents/{byHand}/investigate", null);
        await owner.PatchAsJsonAsync($"/api/v1/projects/{projectId}", new { autoInvestigate = true, autoInvestigateLimit = 1 });
        var automatic = await IncidentAsync(owner, projectId, "Automatic (test data)");
        await RunOnceAsync();
        Assert.Equal(new[] { byHand, automatic }.Order(), (await StartedAsync(projectId)).Order());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(21)]
    public async Task A_limit_outside_1_to_20_is_refused(int limit)
    {
        var (owner, _) = await fixture.CreateSignedInClientAsync();
        var project = await (await owner.PostAsJsonAsync("/api/v1/projects", new { name = "Auto range" })).Content.ReadFromJsonAsync<JsonElement>();
        var response = await owner.PatchAsJsonAsync($"/api/v1/projects/{project.GetProperty("id").GetGuid()}", new { autoInvestigateLimit = limit });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.True((await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("errors").TryGetProperty("autoInvestigateLimit", out _));
    }
}
