using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace HauntOps.Tests;

[Collection("postgres")]
public class IncidentLifecycleTests(PostgresFixture fixture)
{
    private static async Task<Guid> CreateProjectAsync(HttpClient client)
    {
        var r = await client.PostAsJsonAsync("/api/v1/projects", new { name = "lifecycle project" });
        return (await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private static async Task<Guid> CreateServiceAsync(HttpClient client, Guid projectId, string name)
    {
        var r = await client.PostAsJsonAsync($"/api/v1/projects/{projectId}/services", new { name, language = "test-lang" });
        Assert.Equal(HttpStatusCode.Created, r.StatusCode);
        return (await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private static async Task<JsonElement> CreateIncidentAsync(HttpClient client, Guid projectId, Guid? serviceId = null)
    {
        var r = await client.PostAsJsonAsync("/api/v1/incidents",
            new { projectId, title = "lifecycle incident", description = "test", severity = "High", serviceId });
        Assert.Equal(HttpStatusCode.Created, r.StatusCode);
        return await r.Content.ReadFromJsonAsync<JsonElement>();
    }

    [Fact]
    public async Task Resolving_requires_a_note_records_when_and_reopening_clears_it()
    {
        var (client, _) = await fixture.CreateSignedInClientAsync();
        var projectId = await CreateProjectAsync(client);
        var id = (await CreateIncidentAsync(client, projectId)).GetProperty("id").GetGuid();

        var noNote = await client.PatchAsJsonAsync($"/api/v1/incidents/{id}", new { status = "Resolved" });
        Assert.Equal(HttpStatusCode.BadRequest, noNote.StatusCode);
        var toInvestigating = await client.PatchAsJsonAsync($"/api/v1/incidents/{id}", new { status = "Investigating" });
        Assert.Equal(HttpStatusCode.BadRequest, toInvestigating.StatusCode);

        var resolved = await client.PatchAsJsonAsync($"/api/v1/incidents/{id}", new { status = "Resolved", resolutionNote = "Rolled back the release." });
        Assert.Equal(HttpStatusCode.OK, resolved.StatusCode);
        var body = await resolved.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Resolved", body.GetProperty("status").GetString());
        Assert.Equal("Rolled back the release.", body.GetProperty("resolutionNote").GetString());
        Assert.Equal(JsonValueKind.String, body.GetProperty("resolvedAt").ValueKind);

        var dash = await client.GetFromJsonAsync<JsonElement>("/api/v1/dashboard");
        Assert.Contains(dash.GetProperty("recentlyResolved").EnumerateArray(), i => i.GetProperty("id").GetGuid() == id);

        var reopened = await (await client.PatchAsJsonAsync($"/api/v1/incidents/{id}", new { status = "Open" })).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Open", reopened.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, reopened.GetProperty("resolvedAt").ValueKind);
        Assert.Equal(JsonValueKind.Null, reopened.GetProperty("resolutionNote").ValueKind);

        await using var db = fixture.CreateDbContext();
        var types = await db.IncidentEvents.Where(e => e.IncidentId == id).OrderBy(e => e.Sequence).Select(e => e.Type).ToListAsync();
        Assert.Equal(["incident.resolved", "incident.reopened"], types);
    }

    [Fact]
    public async Task Severity_and_service_can_change_and_services_must_belong_to_the_project()
    {
        var (client, _) = await fixture.CreateSignedInClientAsync();
        var projectId = await CreateProjectAsync(client);
        var otherProject = await CreateProjectAsync(client);
        var api = await CreateServiceAsync(client, projectId, "api");
        var foreign = await CreateServiceAsync(client, otherProject, "elsewhere");

        var bad = await client.PostAsJsonAsync("/api/v1/incidents", new { projectId, title = "t", description = "d", severity = "Low", serviceId = foreign });
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);

        var incident = await CreateIncidentAsync(client, projectId, api);
        Assert.Equal("api", incident.GetProperty("serviceName").GetString());
        var id = incident.GetProperty("id").GetGuid();

        Assert.Equal(HttpStatusCode.BadRequest, (await client.PatchAsJsonAsync($"/api/v1/incidents/{id}", new { serviceId = foreign })).StatusCode);
        var changed = await (await client.PatchAsJsonAsync($"/api/v1/incidents/{id}", new { severity = "Critical", clearService = true }))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Critical", changed.GetProperty("severity").GetString());
        Assert.Equal(JsonValueKind.Null, changed.GetProperty("serviceId").ValueKind);

        // Filter by service.
        await CreateIncidentAsync(client, projectId, api);
        var filtered = await client.GetFromJsonAsync<JsonElement>($"/api/v1/incidents?projectId={projectId}&serviceId={api}");
        Assert.Equal(1, filtered.GetProperty("total").GetInt32());
    }

    [Fact]
    public async Task Services_are_owner_managed_unique_per_project_and_isolated()
    {
        var (owner, _) = await fixture.CreateSignedInClientAsync();
        var memberEmail = $"svc-{Guid.NewGuid():N}@example.test";
        var (member, _) = await fixture.CreateSignedInClientAsync(memberEmail);
        var (outsider, _) = await fixture.CreateSignedInClientAsync();
        var projectId = await CreateProjectAsync(owner);
        (await owner.PostAsJsonAsync($"/api/v1/projects/{projectId}/members", new { email = memberEmail })).EnsureSuccessStatusCode();

        var serviceId = await CreateServiceAsync(owner, projectId, "checkout");
        Assert.Equal(HttpStatusCode.Conflict, (await owner.PostAsJsonAsync($"/api/v1/projects/{projectId}/services", new { name = "checkout" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PostAsJsonAsync($"/api/v1/projects/{projectId}/services", new { name = "" })).StatusCode);

        var list = await member.GetFromJsonAsync<List<JsonElement>>($"/api/v1/projects/{projectId}/services");
        Assert.Single(list!);
        Assert.Equal(HttpStatusCode.Forbidden, (await member.PostAsJsonAsync($"/api/v1/projects/{projectId}/services", new { name = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await member.DeleteAsync($"/api/v1/projects/{projectId}/services/{serviceId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await outsider.GetAsync($"/api/v1/projects/{projectId}/services")).StatusCode);

        // Deleting a service keeps its incidents and clears their link.
        var incident = await CreateIncidentAsync(owner, projectId, serviceId);
        Assert.Equal(HttpStatusCode.NoContent, (await owner.DeleteAsync($"/api/v1/projects/{projectId}/services/{serviceId}")).StatusCode);
        var after = await owner.GetFromJsonAsync<JsonElement>($"/api/v1/incidents/{incident.GetProperty("id").GetGuid()}");
        Assert.Equal(JsonValueKind.Null, after.GetProperty("serviceId").ValueKind);
    }

    [Fact]
    public async Task Other_users_cannot_update_an_incident()
    {
        var (owner, _) = await fixture.CreateSignedInClientAsync();
        var (outsider, _) = await fixture.CreateSignedInClientAsync();
        var projectId = await CreateProjectAsync(owner);
        var id = (await CreateIncidentAsync(owner, projectId)).GetProperty("id").GetGuid();
        var response = await outsider.PatchAsJsonAsync($"/api/v1/incidents/{id}", new { status = "Resolved", resolutionNote = "not mine" });
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        var still = await owner.GetFromJsonAsync<JsonElement>($"/api/v1/incidents/{id}");
        Assert.Equal("Open", still.GetProperty("status").GetString());
    }

    [Fact]
    public async Task Investigating_a_resolved_incident_keeps_it_resolved()
    {
        var (client, _) = await fixture.CreateSignedInClientAsync();
        var projectId = await CreateProjectAsync(client);
        var id = (await CreateIncidentAsync(client, projectId)).GetProperty("id").GetGuid();
        (await client.PatchAsJsonAsync($"/api/v1/incidents/{id}", new { status = "Resolved", resolutionNote = "fixed" })).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Accepted, (await client.PostAsync($"/api/v1/incidents/{id}/investigate", null)).StatusCode);
        var after = await client.GetFromJsonAsync<JsonElement>($"/api/v1/incidents/{id}");
        Assert.Equal("Resolved", after.GetProperty("status").GetString());
    }
}
