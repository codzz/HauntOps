using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HauntOps.Domain;

namespace HauntOps.Tests;

[Collection("postgres")]
public class ReportTests(PostgresFixture fixture)
{
    private async Task<(Guid IncidentId, Guid InvestigationId)> SeedAsync(HttpClient client)
    {
        var project = await client.PostAsJsonAsync("/api/v1/projects", new { name = "Report project" });
        var projectId = (await project.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var incident = await client.PostAsJsonAsync("/api/v1/incidents", new { projectId, title = "Report incident", description = "test", severity = "High" });
        var incidentId = (await incident.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var started = await client.PostAsync($"/api/v1/incidents/{incidentId}/investigate", null);
        var investigationId = (await started.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        return (incidentId, investigationId);
    }

    private async Task AddReportAsync(Guid incidentId, Guid investigationId)
    {
        await using var db = fixture.CreateDbContext();
        var projectId = db.Incidents.Single(i => i.Id == incidentId).ProjectId;
        db.IncidentReports.Add(new IncidentReport
        {
            Id = Guid.NewGuid(), ProjectId = projectId, IncidentId = incidentId, InvestigationId = investigationId,
            Markdown = "# Incident report: Report incident\n\n<script>alert(1)</script>\n", Content = """{"headline":"test data"}""",
            Origin = DataOrigin.Live, CreatedAt = DateTimeOffset.UtcNow
        });
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task Report_is_returned_and_downloadable_as_markdown()
    {
        var (client, _) = await fixture.CreateSignedInClientAsync();
        var (incidentId, investigationId) = await SeedAsync(client);
        Assert.Equal(HttpStatusCode.NoContent, (await client.GetAsync($"/api/v1/incidents/{incidentId}/report")).StatusCode);

        await AddReportAsync(incidentId, investigationId);
        var report = await client.GetFromJsonAsync<JsonElement>($"/api/v1/incidents/{incidentId}/report?investigationId={investigationId}");
        Assert.Equal("test data", report.GetProperty("content").GetProperty("headline").GetString());

        var md = await client.GetAsync($"/api/v1/incidents/{incidentId}/report.md");
        Assert.Equal(HttpStatusCode.OK, md.StatusCode);
        Assert.Equal("text/markdown", md.Content.Headers.ContentType!.MediaType);
        Assert.Equal("attachment", md.Content.Headers.ContentDisposition!.DispositionType);
        Assert.StartsWith("# Incident report", await md.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Reports_of_another_users_incident_are_not_found()
    {
        var (alice, _) = await fixture.CreateSignedInClientAsync();
        var (bob, _) = await fixture.CreateSignedInClientAsync();
        var (incidentId, investigationId) = await SeedAsync(alice);
        await AddReportAsync(incidentId, investigationId);
        Assert.Equal(HttpStatusCode.NotFound, (await bob.GetAsync($"/api/v1/incidents/{incidentId}/report")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await bob.GetAsync($"/api/v1/incidents/{incidentId}/report.md")).StatusCode);
    }
}
