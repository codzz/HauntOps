using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HauntOps.Domain;
using Microsoft.EntityFrameworkCore;

namespace HauntOps.Tests;

[Collection("postgres")]
public class OperationsTests(PostgresFixture fixture)
{
    private async Task<(Guid IncidentId, Guid InvestigationId, Guid JobId)> DeadLetteredJobAsync(HttpClient owner)
    {
        var project = await owner.PostAsJsonAsync("/api/v1/projects", new { name = "ops project" });
        var projectId = (await project.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var incident = await owner.PostAsJsonAsync("/api/v1/incidents", new { projectId, title = "ops incident", description = "d", severity = "High" });
        var incidentId = (await incident.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var inv = await owner.PostAsync($"/api/v1/incidents/{incidentId}/investigate", null);
        var investigationId = (await inv.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        // What the worker leaves behind after the last attempt fails.
        await using var db = fixture.CreateDbContext();
        var job = await db.InvestigationJobs.SingleAsync(j => j.InvestigationId == investigationId);
        job.Status = JobStatus.DeadLettered;
        job.Attempts = job.MaxAttempts;
        job.LastError = "TimeoutError: test failure";
        var investigation = await db.Investigations.SingleAsync(v => v.Id == investigationId);
        investigation.Status = InvestigationStatus.Failed;
        investigation.CompletedAt = DateTimeOffset.UtcNow;
        (await db.Incidents.SingleAsync(i => i.Id == incidentId)).Status = IncidentStatus.Open;
        await db.SaveChangesAsync();
        return (incidentId, investigationId, job.Id);
    }

    [Fact]
    public async Task Only_admins_can_see_and_retry_jobs()
    {
        var (owner, _) = await fixture.CreateSignedInClientAsync();
        var (_, _, jobId) = await DeadLetteredJobAsync(owner);
        Assert.Equal(HttpStatusCode.Unauthorized, (await fixture.CreateClient().GetAsync("/api/v1/admin/jobs")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await owner.GetAsync("/api/v1/admin/jobs")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await owner.PostAsync($"/api/v1/admin/jobs/{jobId}/retry", null)).StatusCode);
    }

    [Fact]
    public async Task An_admin_retry_requeues_the_same_job_and_records_an_event()
    {
        var (owner, _) = await fixture.CreateSignedInClientAsync();
        var (admin, _) = await fixture.CreateSignedInClientAsync(isAdmin: true, origin: DataOrigin.Live);
        var (incidentId, investigationId, jobId) = await DeadLetteredJobAsync(owner);

        var list = await admin.GetFromJsonAsync<JsonElement>("/api/v1/admin/jobs?status=DeadLettered");
        var item = list.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("jobId").GetGuid() == jobId);
        Assert.Equal("TimeoutError: test failure", item.GetProperty("lastError").GetString());
        Assert.True(list.GetProperty("counts").GetProperty("DeadLettered").GetInt32() >= 1);

        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsync($"/api/v1/admin/jobs/{jobId}/retry", null)).StatusCode);
        // Retrying a job that is already queued is refused.
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsync($"/api/v1/admin/jobs/{jobId}/retry", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.PostAsync($"/api/v1/admin/jobs/{Guid.NewGuid()}/retry", null)).StatusCode);

        await using var db = fixture.CreateDbContext();
        var job = await db.InvestigationJobs.SingleAsync(j => j.Id == jobId);
        Assert.Equal(JobStatus.Queued, job.Status);
        Assert.Equal(0, job.Attempts);
        Assert.Null(job.LockedBy);
        Assert.Equal(InvestigationStatus.Queued, (await db.Investigations.SingleAsync(v => v.Id == investigationId)).Status);
        Assert.Equal(IncidentStatus.Investigating, (await db.Incidents.SingleAsync(i => i.Id == incidentId)).Status);
        var evt = await db.IncidentEvents.SingleAsync(e => e.InvestigationId == investigationId && e.Type == "investigation.retry_requested");
        Assert.Single((await db.OutboxMessages.ToListAsync()).Where(o => o.Payload.Contains(evt.Id.ToString())));
    }

    [Fact]
    public async Task Retry_is_refused_while_another_investigation_of_the_incident_is_active()
    {
        var (owner, _) = await fixture.CreateSignedInClientAsync();
        var (admin, _) = await fixture.CreateSignedInClientAsync(isAdmin: true, origin: DataOrigin.Live);
        var (incidentId, investigationId, jobId) = await DeadLetteredJobAsync(owner);
        // A new investigation was started after the failure.
        Assert.Equal(HttpStatusCode.Accepted, (await owner.PostAsync($"/api/v1/incidents/{incidentId}/investigate", null)).StatusCode);

        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsync($"/api/v1/admin/jobs/{jobId}/retry", null)).StatusCode);
        await using var db = fixture.CreateDbContext();
        Assert.Equal(JobStatus.DeadLettered, (await db.InvestigationJobs.SingleAsync(j => j.Id == jobId)).Status);
        Assert.Equal(InvestigationStatus.Failed, (await db.Investigations.SingleAsync(v => v.Id == investigationId)).Status);
    }
}
