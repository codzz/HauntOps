using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HauntOps.Domain;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using NJsonSchema;

namespace HauntOps.Tests;

[Collection("postgres")]
public class LogsAndEvidenceTests(PostgresFixture fixture)
{
    private static object Record(string message, string level = "error", string? recordId = null, DateTimeOffset? at = null) => new
    {
        recordId,
        timestamp = (at ?? DateTimeOffset.UtcNow.AddMinutes(-5)).ToString("O"),
        level,
        service = "test-service",
        message,
        requestId = "req-1",
        attributes = new Dictionary<string, object> { ["http.status_code"] = 500 }
    };

    [Fact]
    public async Task Valid_records_are_stored_and_records_with_a_known_id_are_skipped()
    {
        var (client, _) = await fixture.CreateSignedInClientAsync();
        var projectId = await CreateProjectAsync(client);

        var first = await client.PostAsJsonAsync($"/api/v1/projects/{projectId}/logs",
            new { source = "app.jsonl", records = new[] { Record("boom", recordId: "r1"), Record("ok", "info", "r2"), Record("no id") } });
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        var a = await first.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(3, a.GetProperty("accepted").GetInt32());

        var second = await client.PostAsJsonAsync($"/api/v1/projects/{projectId}/logs",
            new { source = "app.jsonl", records = new[] { Record("boom", recordId: "r1"), Record("new", recordId: "r3") } });
        var b = await second.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(1, b.GetProperty("accepted").GetInt32());
        Assert.Equal(1, b.GetProperty("duplicates").GetInt32());

        await using var db = fixture.CreateDbContext();
        var stored = await db.LogRecords.Where(l => l.ProjectId == projectId).ToListAsync();
        Assert.Equal(4, stored.Count);
        var boom = stored.Single(l => l.SourceRecordId == "r1");
        Assert.Equal(LogSeverity.Error, boom.Level);
        Assert.Equal("req-1", boom.RequestId);
        Assert.Equal(DataOrigin.Live, boom.Origin);
        Assert.Contains("http.status_code", boom.Attributes);
    }

    [Fact]
    public async Task Invalid_batches_are_rejected_with_problem_details_and_nothing_is_stored()
    {
        var (client, _) = await fixture.CreateSignedInClientAsync();
        var projectId = await CreateProjectAsync(client);

        var missingMessage = await client.PostAsJsonAsync($"/api/v1/projects/{projectId}/logs",
            new { source = "app.jsonl", records = new[] { Record("fine"), Record("") } });
        Assert.Equal(HttpStatusCode.BadRequest, missingMessage.StatusCode);
        Assert.Equal("application/problem+json", missingMessage.Content.Headers.ContentType?.MediaType);
        var problem = await missingMessage.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(problem.GetProperty("errors").TryGetProperty("records[1].message", out _));

        var future = await client.PostAsJsonAsync($"/api/v1/projects/{projectId}/logs",
            new { source = "app.jsonl", records = new[] { Record("later", at: DateTimeOffset.UtcNow.AddDays(3)) } });
        Assert.Equal(HttpStatusCode.BadRequest, future.StatusCode);

        var badSource = await client.PostAsJsonAsync($"/api/v1/projects/{projectId}/logs",
            new { source = "../etc passwd", records = new[] { Record("x") } });
        Assert.Equal(HttpStatusCode.BadRequest, badSource.StatusCode);

        var tooMany = await client.PostAsJsonAsync($"/api/v1/projects/{projectId}/logs",
            new { source = "app.jsonl", records = Enumerable.Range(0, 1001).Select(i => Record($"m{i}")).ToArray() });
        Assert.Equal(HttpStatusCode.BadRequest, tooMany.StatusCode);

        var badLevel = await client.PostAsJsonAsync($"/api/v1/projects/{projectId}/logs",
            new { source = "app.jsonl", records = new[] { Record("x", level: "catastrophic") } });
        Assert.True(badLevel.StatusCode == HttpStatusCode.BadRequest,
            $"unknown level returned {(int)badLevel.StatusCode}: {await badLevel.Content.ReadAsStringAsync()}");

        await using var db = fixture.CreateDbContext();
        Assert.Equal(0, await db.LogRecords.CountAsync(l => l.ProjectId == projectId));
    }

    [Fact]
    public async Task Logs_cannot_be_sent_to_another_users_project()
    {
        var (alice, _) = await fixture.CreateSignedInClientAsync();
        var (bob, _) = await fixture.CreateSignedInClientAsync();
        var bobProject = await CreateProjectAsync(bob);

        var response = await alice.PostAsJsonAsync($"/api/v1/projects/{bobProject}/logs",
            new { source = "app.jsonl", records = new[] { Record("planted") } });
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await fixture.CreateClient().PostAsJsonAsync($"/api/v1/projects/{bobProject}/logs",
            new { source = "app.jsonl", records = new[] { Record("anonymous") } })).StatusCode);

        await using var db = fixture.CreateDbContext();
        Assert.Equal(0, await db.LogRecords.CountAsync(l => l.ProjectId == bobProject));
    }

    [Fact]
    public async Task Evidence_is_returned_in_the_contract_shape_and_only_to_project_members()
    {
        var (alice, _) = await fixture.CreateSignedInClientAsync();
        var (bob, _) = await fixture.CreateSignedInClientAsync();
        var projectId = await CreateProjectAsync(bob);
        var incident = await bob.PostAsJsonAsync("/api/v1/incidents", new { projectId, title = "t", description = "d", severity = "High" });
        var incidentId = (await incident.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var investigation = await bob.PostAsync($"/api/v1/incidents/{incidentId}/investigate", null);
        var investigationId = (await investigation.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        await using (var db = fixture.CreateDbContext())
        {
            db.Evidence.Add(new Evidence
            {
                Id = Guid.NewGuid(), ProjectId = projectId, IncidentId = incidentId, InvestigationId = investigationId,
                Type = EvidenceType.Log, Provider = "log_investigator", SourceRef = "log_records/x", Title = "Recurring error",
                Summary = "12 records", OccurredAt = DateTimeOffset.UtcNow, CollectedAt = DateTimeOffset.UtcNow,
                Excerpt = "line", Metadata = "{\"recordIds\":[\"x\"]}", Reliability = 0.9m, ReliabilityNotes = "structured logs",
                Origin = DataOrigin.Demo
            });
            await db.SaveChangesAsync();
        }

        var body = await bob.GetStringAsync($"/api/v1/incidents/{incidentId}/evidence?investigationId={investigationId}");
        using var doc = JsonDocument.Parse(body);
        var item = Assert.Single(doc.RootElement.EnumerateArray());
        var schema = await JsonSchema.FromFileAsync(RepoFile("contracts", "evidence-item.schema.json"));
        Assert.Empty(schema.Validate(item.GetRawText()));
        Assert.Equal("Demo", item.GetProperty("origin").GetString());
        Assert.Equal(0.9, item.GetProperty("reliability").GetDouble());

        Assert.Equal(HttpStatusCode.NotFound, (await alice.GetAsync($"/api/v1/incidents/{incidentId}/evidence")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await alice.GetAsync($"/api/v1/incidents/{incidentId}/evidence?investigationId={investigationId}")).StatusCode);
    }

    [Fact]
    public async Task Incident_start_time_in_the_future_is_rejected()
    {
        var (client, _) = await fixture.CreateSignedInClientAsync();
        var projectId = await CreateProjectAsync(client);
        var response = await client.PostAsJsonAsync("/api/v1/incidents",
            new { projectId, title = "t", description = "d", severity = "Low", occurredAt = DateTimeOffset.UtcNow.AddDays(1) });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var ok = await client.PostAsJsonAsync("/api/v1/incidents",
            new { projectId, title = "t", description = "d", severity = "Low", occurredAt = DateTimeOffset.UtcNow.AddHours(-1) });
        Assert.Equal(HttpStatusCode.Created, ok.StatusCode);
    }

    [Fact]
    public async Task Demo_profile_loads_the_log_fixture_as_demo_data_once()
    {
        var demoDir = Path.GetDirectoryName(RepoFile("demo", "sample-ecommerce", "README.md"))!;
        using var demo = fixture.WithWebHostBuilder(b => b
            .UseSetting("HAUNTOPS_PROFILE", "demo")
            .UseSetting("HAUNTOPS_DEMO_DIR", Path.GetDirectoryName(demoDir)!));
        _ = demo.CreateClient();
        // A second start must not load the fixture again.
        using var again = fixture.WithWebHostBuilder(b => b
            .UseSetting("HAUNTOPS_PROFILE", "demo")
            .UseSetting("HAUNTOPS_DEMO_DIR", Path.GetDirectoryName(demoDir)!));
        _ = again.CreateClient();

        var fixtureLines = File.ReadLines(Path.Combine(demoDir, "logs", "app.jsonl")).Count(l => l.Trim().Length > 0);
        await using var db = fixture.CreateDbContext();
        var project = await db.Projects.SingleAsync(p => p.Origin == DataOrigin.Demo && p.Name == "Sample e-commerce (DEMO DATA)");
        var logs = await db.LogRecords.Where(l => l.ProjectId == project.Id).ToListAsync();
        Assert.Equal(fixtureLines, logs.Count);
        Assert.All(logs, l => Assert.Equal(DataOrigin.Demo, l.Origin));
        Assert.Equal(3, await db.ProjectServices.CountAsync(s => s.ProjectId == project.Id));
        var incident = await db.Incidents.SingleAsync(i => i.ProjectId == project.Id);
        Assert.Equal(new DateTimeOffset(2026, 1, 15, 10, 0, 0, TimeSpan.Zero), incident.OccurredAt);
        Assert.Equal(RepositoryKind.Local, project.RepositoryKind);
        Assert.Equal("local:sample-ecommerce", project.RepositoryUrl);

        var inventory = await db.Projects.SingleAsync(p => p.Origin == DataOrigin.Demo && p.Name == "Inventory service (DEMO DATA)");
        var inventoryLines = File.ReadLines(Path.Combine(Path.GetDirectoryName(demoDir)!, "inventory-service", "logs", "app.jsonl"))
            .Count(l => l.Trim().Length > 0);
        Assert.Equal(inventoryLines, await db.LogRecords.CountAsync(l => l.ProjectId == inventory.Id && l.Origin == DataOrigin.Demo));
        Assert.Equal("local:inventory-service", inventory.RepositoryUrl);
        Assert.Equal(new DateTimeOffset(2026, 2, 6, 14, 30, 0, TimeSpan.Zero),
            (await db.Incidents.SingleAsync(i => i.ProjectId == inventory.Id)).OccurredAt);
    }

    private static async Task<Guid> CreateProjectAsync(HttpClient client)
    {
        var response = await client.PostAsJsonAsync("/api/v1/projects", new { name = "logs test project" });
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    internal static string RepoFile(params string[] parts)
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine([dir.FullName, .. parts]);
            if (File.Exists(candidate)) return candidate;
        }
        throw new FileNotFoundException($"Could not find {Path.Combine(parts)} above {AppContext.BaseDirectory}.");
    }
}
