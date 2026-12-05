using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using HauntOps.Domain;
using Microsoft.EntityFrameworkCore;
using NJsonSchema;

namespace HauntOps.Tests;

[Collection("postgres")]
public class SchemaTests(PostgresFixture fixture)
{
    private static readonly string[] ExpectedTables =
    [
        "users", "projects", "project_members", "project_services", "incidents", "investigations",
        "investigation_jobs", "agent_runs", "evidence", "hypotheses", "hypothesis_evidence",
        "incident_events", "incident_reports", "approvals", "outbox_messages"
    ];

    [Fact]
    public async Task Health_endpoint_reports_database_up_after_startup_migrations()
    {
        var response = await fixture.CreateClient().GetAsync("/health");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<Dictionary<string, string>>();
        Assert.Equal("healthy", body!["status"]);
        Assert.Equal("up", body["database"]);
    }

    [Fact]
    public async Task Migrations_create_every_table_in_the_slice()
    {
        _ = fixture.CreateClient(); // ensure the host (and its migrations) ran
        await using var db = fixture.CreateDbContext();
        var tables = await db.Database
            .SqlQueryRaw<string>("SELECT table_name AS \"Value\" FROM information_schema.tables WHERE table_schema = 'public'")
            .ToListAsync();
        foreach (var expected in ExpectedTables)
            Assert.Contains(expected, tables);
    }

    [Fact]
    public async Task User_email_must_be_unique()
    {
        _ = fixture.CreateClient();
        await using var db = fixture.CreateDbContext();
        db.Users.Add(NewUser("dup@example.test"));
        await db.SaveChangesAsync();

        await using var second = fixture.CreateDbContext();
        second.Users.Add(NewUser("dup@example.test"));
        await Assert.ThrowsAsync<DbUpdateException>(() => second.SaveChangesAsync());
    }

    [Fact]
    public async Task Job_idempotency_key_must_be_unique()
    {
        _ = fixture.CreateClient();
        var (projectId, incidentId) = await SeedProjectAndIncidentAsync();
        await using var db = fixture.CreateDbContext();
        var investigation = new Investigation { Id = Guid.NewGuid(), ProjectId = projectId, IncidentId = incidentId, CreatedAt = DateTimeOffset.UtcNow };
        db.Investigations.Add(investigation);
        db.InvestigationJobs.Add(NewJob(projectId, investigation.Id, "key-1"));
        await db.SaveChangesAsync();

        await using var second = fixture.CreateDbContext();
        second.InvestigationJobs.Add(NewJob(projectId, investigation.Id, "key-1"));
        await Assert.ThrowsAsync<DbUpdateException>(() => second.SaveChangesAsync());
    }

    [Fact]
    public async Task Evidence_reliability_must_be_between_zero_and_one()
    {
        _ = fixture.CreateClient();
        var (projectId, incidentId) = await SeedProjectAndIncidentAsync();
        await using var db = fixture.CreateDbContext();
        var investigation = new Investigation { Id = Guid.NewGuid(), ProjectId = projectId, IncidentId = incidentId, CreatedAt = DateTimeOffset.UtcNow };
        db.Investigations.Add(investigation);
        db.Evidence.Add(new Evidence
        {
            Id = Guid.NewGuid(), ProjectId = projectId, IncidentId = incidentId, InvestigationId = investigation.Id,
            Type = EvidenceType.Log, Provider = "test", Title = "t", Summary = "s",
            CollectedAt = DateTimeOffset.UtcNow, Reliability = 1.5m, Origin = DataOrigin.Demo
        });
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
    }

    [Fact]
    public async Task Hypothesis_cannot_cite_evidence_that_does_not_exist()
    {
        _ = fixture.CreateClient();
        var (projectId, incidentId) = await SeedProjectAndIncidentAsync();
        await using var db = fixture.CreateDbContext();
        var investigation = new Investigation { Id = Guid.NewGuid(), ProjectId = projectId, IncidentId = incidentId, CreatedAt = DateTimeOffset.UtcNow };
        var hypothesis = new Hypothesis { Id = Guid.NewGuid(), ProjectId = projectId, InvestigationId = investigation.Id, Explanation = "e", ScoreRationale = "r" };
        db.Investigations.Add(investigation);
        db.Hypotheses.Add(hypothesis);
        db.HypothesisEvidence.Add(new HypothesisEvidence { HypothesisId = hypothesis.Id, EvidenceId = Guid.NewGuid(), Relation = EvidenceRelation.Supporting });
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
    }

    [Fact]
    public async Task Event_sequence_is_assigned_by_the_database_in_increasing_order()
    {
        _ = fixture.CreateClient();
        var (projectId, incidentId) = await SeedProjectAndIncidentAsync();
        await using var db = fixture.CreateDbContext();
        var first = NewEvent(projectId, incidentId, "a");
        var second = NewEvent(projectId, incidentId, "b");
        db.IncidentEvents.Add(first);
        await db.SaveChangesAsync();
        db.IncidentEvents.Add(second);
        await db.SaveChangesAsync();
        Assert.True(first.Sequence > 0);
        Assert.True(second.Sequence > first.Sequence);
    }

    [Fact]
    public async Task Incident_idempotency_key_is_unique_per_project_and_nulls_are_allowed()
    {
        _ = fixture.CreateClient();
        var (projectId, _) = await SeedProjectAndIncidentAsync();
        await using var db = fixture.CreateDbContext();
        db.Incidents.Add(NewIncident(projectId, key: null));
        db.Incidents.Add(NewIncident(projectId, key: null));
        db.Incidents.Add(NewIncident(projectId, key: "webhook-1"));
        await db.SaveChangesAsync();

        await using var second = fixture.CreateDbContext();
        second.Incidents.Add(NewIncident(projectId, key: "webhook-1"));
        await Assert.ThrowsAsync<DbUpdateException>(() => second.SaveChangesAsync());
    }

    // Detector event payloads (contracts/detection-*-event.schema.json). These need no database.
    public static TheoryData<string> DetectionEventSchemas => new()
    {
        "detection-created-event.schema.json",
        "detection-linked-event.schema.json"
    };

    [Theory]
    [MemberData(nameof(DetectionEventSchemas))]
    public async Task Detection_event_sample_payload_validates(string schemaFile)
    {
        var schema = await JsonSchema.FromFileAsync(LogsAndEvidenceTests.RepoFile("contracts", schemaFile));
        Assert.Empty(schema.Validate(DetectionEventSample(schemaFile).ToJsonString()));
    }

    [Theory]
    [MemberData(nameof(DetectionEventSchemas))]
    public async Task Detection_event_payload_with_an_extra_message_field_is_rejected(string schemaFile)
    {
        var schema = await JsonSchema.FromFileAsync(LogsAndEvidenceTests.RepoFile("contracts", schemaFile));
        var payload = DetectionEventSample(schemaFile);
        payload["message"] = "raw log message text";
        Assert.NotEmpty(schema.Validate(payload.ToJsonString()));
    }

    [Theory]
    [MemberData(nameof(DetectionEventSchemas))]
    public async Task Detection_event_payload_without_detection_record_id_is_rejected(string schemaFile)
    {
        var schema = await JsonSchema.FromFileAsync(LogsAndEvidenceTests.RepoFile("contracts", schemaFile));
        var payload = DetectionEventSample(schemaFile);
        Assert.True(payload.Remove("detectionRecordId"));
        Assert.NotEmpty(schema.Validate(payload.ToJsonString()));
    }

    private static JsonObject DetectionEventSample(string schemaFile)
    {
        var payload = new JsonObject
        {
            ["detectionRecordId"] = Guid.NewGuid().ToString(),
            ["recordCount"] = 12,
            ["window"] = new JsonObject
            {
                ["start"] = "2026-02-06T14:00:00Z",
                ["end"] = "2026-02-06T14:05:00Z",
                ["minutes"] = 5
            },
            ["messagePattern"] = "timeout after <n>ms"
        };
        if (schemaFile == "detection-created-event.schema.json")
        {
            payload["source"] = "auto:logs";
            payload["lookBack"] = false;
        }
        else
        {
            payload["outcome"] = "LinkedOpen";
        }
        return payload;
    }

    private async Task<(Guid ProjectId, Guid IncidentId)> SeedProjectAndIncidentAsync()
    {
        await using var db = fixture.CreateDbContext();
        var project = new Project { Id = Guid.NewGuid(), Name = "test project", CreatedAt = DateTimeOffset.UtcNow, Origin = DataOrigin.Demo };
        var incident = NewIncident(project.Id, key: null);
        db.Projects.Add(project);
        db.Incidents.Add(incident);
        await db.SaveChangesAsync();
        return (project.Id, incident.Id);
    }

    private static User NewUser(string email) => new()
    {
        Id = Guid.NewGuid(), Email = email, DisplayName = "Test", PasswordHash = "not-a-real-hash",
        Origin = DataOrigin.Demo, CreatedAt = DateTimeOffset.UtcNow
    };

    private static Incident NewIncident(Guid projectId, string? key) => new()
    {
        Id = Guid.NewGuid(), ProjectId = projectId, Title = "test incident", Description = "test",
        Severity = IncidentSeverity.High, Origin = DataOrigin.Demo, CreatedAt = DateTimeOffset.UtcNow, IdempotencyKey = key
    };

    private static InvestigationJob NewJob(Guid projectId, Guid investigationId, string key) => new()
    {
        Id = Guid.NewGuid(), ProjectId = projectId, InvestigationId = investigationId, IdempotencyKey = key,
        AvailableAt = DateTimeOffset.UtcNow, CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow
    };

    private static IncidentEvent NewEvent(Guid projectId, Guid incidentId, string type) => new()
    {
        Id = Guid.NewGuid(), ProjectId = projectId, IncidentId = incidentId, Type = type,
        Origin = DataOrigin.Demo, CreatedAt = DateTimeOffset.UtcNow
    };
}
