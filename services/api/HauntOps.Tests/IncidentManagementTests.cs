using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using HauntOps.Domain;
using Microsoft.EntityFrameworkCore;

namespace HauntOps.Tests;

/// <summary>Editing, deleting and cancelling, the incident history, and incidents closed by resolved alerts. Test data only.</summary>
[Collection("postgres")]
public class IncidentManagementTests(PostgresFixture fixture)
{
    private static async Task<JsonElement> Json(HttpResponseMessage r)
    {
        Assert.True(r.IsSuccessStatusCode, $"{(int)r.StatusCode}: {await r.Content.ReadAsStringAsync()}");
        return await r.Content.ReadFromJsonAsync<JsonElement>();
    }

    private async Task<(HttpClient Owner, Guid ProjectId, Guid IncidentId)> SetupAsync()
    {
        var (owner, _) = await fixture.CreateSignedInClientAsync();
        var project = await Json(await owner.PostAsJsonAsync("/api/v1/projects", new { name = "Incident management" }));
        var projectId = project.GetProperty("id").GetGuid();
        var incident = await Json(await owner.PostAsJsonAsync("/api/v1/incidents",
            new { projectId, title = "Original title", description = "Original description", severity = "Low" }));
        return (owner, projectId, incident.GetProperty("id").GetGuid());
    }

    [Fact]
    public async Task Title_and_description_can_be_corrected_and_the_change_appears_in_the_history()
    {
        var (owner, _, id) = await SetupAsync();
        var updated = await Json(await owner.PatchAsJsonAsync($"/api/v1/incidents/{id}", new { title = "Corrected title", description = "Better description" }));
        Assert.Equal("Corrected title", updated.GetProperty("title").GetString());
        Assert.Equal("Better description", updated.GetProperty("description").GetString());

        var refused = await owner.PatchAsJsonAsync($"/api/v1/incidents/{id}", new { title = " " });
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);

        var history = await owner.GetFromJsonAsync<JsonElement>($"/api/v1/incidents/{id}/history");
        var types = history.EnumerateArray().Select(e => e.GetProperty("type").GetString()).ToList();
        Assert.Equal("incident.created", types[0]);
        var edit = history.EnumerateArray().Single(e => e.GetProperty("type").GetString() == "incident.updated");
        Assert.Equal("Test User", edit.GetProperty("actor").GetString());
        Assert.Contains("title", edit.GetProperty("payload").GetProperty("changed").EnumerateArray().Select(c => c.GetString()));
    }

    [Fact]
    public async Task Reopening_keeps_the_resolution_note_stored()
    {
        var (owner, _, id) = await SetupAsync();
        await Json(await owner.PatchAsJsonAsync($"/api/v1/incidents/{id}", new { status = "Resolved", resolutionNote = "Rolled back the release" }));
        await Json(await owner.PatchAsJsonAsync($"/api/v1/incidents/{id}", new { status = "Open" }));
        await using var db = fixture.CreateDbContext();
        Assert.Equal("Rolled back the release", (await db.Incidents.SingleAsync(i => i.Id == id)).ResolutionNote);
        var history = await owner.GetFromJsonAsync<JsonElement>($"/api/v1/incidents/{id}/history");
        Assert.Contains(history.EnumerateArray(), e => e.GetProperty("type").GetString() == "incident.reopened");
    }

    [Fact]
    public async Task Owners_delete_an_incident_but_members_cannot_and_a_running_investigation_must_be_cancelled_first()
    {
        var (owner, projectId, id) = await SetupAsync();
        var (member, memberId) = await fixture.CreateSignedInClientAsync();
        await using (var db = fixture.CreateDbContext())
        {
            db.ProjectMembers.Add(new ProjectMember { ProjectId = projectId, UserId = memberId, Role = ProjectRole.Member });
            await db.SaveChangesAsync();
        }
        Assert.Equal(HttpStatusCode.Forbidden, (await member.DeleteAsync($"/api/v1/incidents/{id}")).StatusCode);

        var investigation = await Json(await owner.PostAsync($"/api/v1/incidents/{id}/investigate", null));
        Assert.Equal(HttpStatusCode.Conflict, (await owner.DeleteAsync($"/api/v1/incidents/{id}")).StatusCode);

        // Any member may cancel.
        var cancelled = await Json(await member.PostAsync($"/api/v1/investigations/{investigation.GetProperty("id").GetGuid()}/cancel", null));
        Assert.Equal("Failed", cancelled.GetProperty("status").GetString());
        Assert.Contains("Cancelled by", cancelled.GetProperty("jobLastError").GetString());

        Assert.Equal(HttpStatusCode.NoContent, (await owner.DeleteAsync($"/api/v1/incidents/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await owner.GetAsync($"/api/v1/incidents/{id}")).StatusCode);
        await using var check = fixture.CreateDbContext();
        Assert.True(await check.AuditEvents.AnyAsync(a => a.Action == "incident.deleted" && a.TargetId == id.ToString()));
    }

    [Fact]
    public async Task Cancelling_takes_the_lease_and_reopens_the_incident_and_cannot_happen_twice()
    {
        var (owner, _, id) = await SetupAsync();
        var investigation = await Json(await owner.PostAsync($"/api/v1/incidents/{id}/investigate", null));
        var investigationId = investigation.GetProperty("id").GetGuid();
        // Pretend a worker holds the job.
        await using (var db = fixture.CreateDbContext())
        {
            await db.InvestigationJobs.Where(j => j.InvestigationId == investigationId).ExecuteUpdateAsync(u => u
                .SetProperty(j => j.Status, JobStatus.Running).SetProperty(j => j.LockedBy, "worker-test")
                .SetProperty(j => j.LeaseExpiresAt, DateTimeOffset.UtcNow.AddMinutes(1)));
        }

        await Json(await owner.PostAsync($"/api/v1/investigations/{investigationId}/cancel", null));
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsync($"/api/v1/investigations/{investigationId}/cancel", null)).StatusCode);

        await using var check = fixture.CreateDbContext();
        var job = await check.InvestigationJobs.SingleAsync(j => j.InvestigationId == investigationId);
        Assert.Equal(JobStatus.Failed, job.Status);
        Assert.Null(job.LockedBy);
        Assert.Equal(IncidentStatus.Open, (await check.Incidents.SingleAsync(i => i.Id == id)).Status);
        Assert.True(await check.IncidentEvents.AnyAsync(e => e.InvestigationId == investigationId && e.Type == "investigation.cancelled"));
    }

    [Fact]
    public async Task A_resolved_alert_closes_the_incident_its_firing_opened()
    {
        var (owner, _) = await fixture.CreateSignedInClientAsync();
        var project = await Json(await owner.PostAsJsonAsync("/api/v1/projects", new { name = "Auto resolve" }));
        var projectId = project.GetProperty("id").GetGuid();
        var token = (await Json(await owner.PostAsync($"/api/v1/projects/{projectId}/alert-token", null))).GetProperty("value").GetString()!;
        var startsAt = DateTimeOffset.UtcNow.AddMinutes(-10).ToString("O");
        string Body(string status) => JsonSerializer.Serialize(new
        {
            version = "4", status, alerts = new[]
            {
                new { status, fingerprint = "auto1", startsAt, labels = new Dictionary<string, string> { ["alertname"] = "HighLatency", ["severity"] = "warning" },
                      annotations = new Dictionary<string, string> { ["summary"] = "p99 above 2s (test data)" } }
            }
        });
        async Task<JsonElement> Send(string status)
        {
            var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/webhooks/alerts/{projectId}/alertmanager")
            { Content = new StringContent(Body(status), Encoding.UTF8, "application/json") };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            return await Json(await fixture.CreateClient().SendAsync(request));
        }

        var fired = await Send("firing");
        var incidentId = fired.GetProperty("incidentIds")[0].GetGuid();
        var resolved = await Send("resolved");
        Assert.Equal(1, resolved.GetProperty("resolved").GetInt32());
        Assert.Equal(0, resolved.GetProperty("ignored").GetInt32());

        var incident = await owner.GetFromJsonAsync<JsonElement>($"/api/v1/incidents/{incidentId}");
        Assert.Equal("Resolved", incident.GetProperty("status").GetString());
        Assert.Contains("stopped firing", incident.GetProperty("resolutionNote").GetString());
        // A second resolved notification finds nothing open.
        Assert.Equal(1, (await Send("resolved")).GetProperty("ignored").GetInt32());
    }
}
