using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HauntOps.Domain;

namespace HauntOps.Tests;

[Collection("postgres")]
public class SearchTests(PostgresFixture fixture)
{
    private static async Task<(Guid ProjectId, Guid IncidentId)> IncidentAsync(HttpClient client, string title, string description)
    {
        var project = await client.PostAsJsonAsync("/api/v1/projects", new { name = $"Search project {Guid.NewGuid():N}" });
        var projectId = (await project.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var incident = await client.PostAsJsonAsync("/api/v1/incidents", new { projectId, title, description, severity = "High" });
        Assert.Equal(HttpStatusCode.Created, incident.StatusCode);
        return (projectId, (await incident.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid());
    }

    private async Task AddEvidenceAsync(HttpClient client, Guid projectId, Guid incidentId, string excerpt)
    {
        var started = await client.PostAsync($"/api/v1/incidents/{incidentId}/investigate", null);
        var investigationId = (await started.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        await using var db = fixture.CreateDbContext();
        db.Evidence.Add(new Evidence
        {
            Id = Guid.NewGuid(), ProjectId = projectId, IncidentId = incidentId, InvestigationId = investigationId,
            Type = EvidenceType.Log, Provider = "test", Title = "Error group (test data)", Summary = "test", Excerpt = excerpt,
            Metadata = "{}", Reliability = 0.9m, Origin = DataOrigin.Live, CollectedAt = DateTimeOffset.UtcNow
        });
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task Search_matches_word_forms_in_incidents_and_evidence_and_marks_the_terms()
    {
        var (client, _) = await fixture.CreateSignedInClientAsync();
        var marker = $"zq{Guid.NewGuid():N}"[..12];
        var (projectId, incidentId) = await IncidentAsync(client, $"Gateway timeouts {marker}", "Requests to the payment gateway timed out.");
        await AddEvidenceAsync(client, projectId, incidentId, $"ERROR {marker} connection refused by upstream");

        var result = await client.GetFromJsonAsync<JsonElement>($"/api/v1/search?q={marker}+timeout");
        var incident = Assert.Single(result.GetProperty("incidents").EnumerateArray());
        Assert.Equal(incidentId, incident.GetProperty("id").GetGuid());
        Assert.Contains("\u27E6", incident.GetProperty("snippet").GetString()); // "timeout" matched "timeouts"

        var evidence = await client.GetFromJsonAsync<JsonElement>($"/api/v1/search?q={marker}+refused");
        var hit = Assert.Single(evidence.GetProperty("evidence").EnumerateArray());
        Assert.Equal(incidentId, hit.GetProperty("incidentId").GetGuid());
        Assert.Contains("\u27E6refused\u27E7", hit.GetProperty("snippet").GetString());
    }

    [Fact]
    public async Task Search_never_returns_another_users_projects()
    {
        var (alice, _) = await fixture.CreateSignedInClientAsync();
        var (bob, _) = await fixture.CreateSignedInClientAsync();
        var marker = $"zq{Guid.NewGuid():N}"[..12];
        var (projectId, incidentId) = await IncidentAsync(alice, $"Private outage {marker}", "Only alice can see this.");
        await AddEvidenceAsync(alice, projectId, incidentId, $"secret detail {marker}");

        var result = await bob.GetFromJsonAsync<JsonElement>($"/api/v1/search?q={marker}");
        Assert.Empty(result.GetProperty("incidents").EnumerateArray());
        Assert.Empty(result.GetProperty("evidence").EnumerateArray());
        Assert.Equal(HttpStatusCode.NotFound, (await bob.GetAsync($"/api/v1/search?q={marker}&projectId={projectId}")).StatusCode);
    }

    [Theory]
    [InlineData("")]
    [InlineData("a")]
    public async Task Search_text_is_validated(string q)
    {
        var (client, _) = await fixture.CreateSignedInClientAsync();
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync($"/api/v1/search?q={q}")).StatusCode);
    }

    [Fact]
    public async Task Search_operators_from_users_are_treated_as_text()
    {
        var (client, _) = await fixture.CreateSignedInClientAsync();
        // websearch_to_tsquery accepts any input without syntax errors; quotes and SQL fragments are just words.
        var response = await client.GetAsync("/api/v1/search?q=" + Uri.EscapeDataString("\"timeout' OR 1=1; DROP TABLE incidents; --"));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }
}
