using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HauntOps.Domain;
using Microsoft.EntityFrameworkCore;

namespace HauntOps.Tests;

/// <summary>
/// Editing an incident report's Markdown. Each save is a revision; the worker's generated Markdown and JSON are kept as
/// they were, and who changed what is recorded. Report text is test data.
/// </summary>
[Collection("postgres")]
public class ReportEditTests(PostgresFixture fixture)
{
    private const string Generated = "# Incident report: Edit incident\n\nGenerated text (test data).\n";

    private static async Task<JsonElement> Ok(HttpResponseMessage r)
    {
        Assert.True(r.IsSuccessStatusCode, $"{(int)r.StatusCode}: {await r.Content.ReadAsStringAsync()}");
        return await r.Content.ReadFromJsonAsync<JsonElement>();
    }

    private async Task<(HttpClient Owner, Guid ProjectId, Guid IncidentId, Guid ReportId)> SeedAsync()
    {
        var (owner, _) = await fixture.CreateSignedInClientAsync(null, false, DataOrigin.Live);
        var projectId = (await Ok(await owner.PostAsJsonAsync("/api/v1/projects", new { name = "Edit project" }))).GetProperty("id").GetGuid();
        var incidentId = (await Ok(await owner.PostAsJsonAsync("/api/v1/incidents",
            new { projectId, title = "Edit incident", description = "test data", severity = "High" }))).GetProperty("id").GetGuid();
        var investigationId = (await Ok(await owner.PostAsync($"/api/v1/incidents/{incidentId}/investigate", null))).GetProperty("id").GetGuid();
        var reportId = Guid.NewGuid();
        await using var db = fixture.CreateDbContext();
        db.IncidentReports.Add(new IncidentReport
        {
            Id = reportId, ProjectId = projectId, IncidentId = incidentId, InvestigationId = investigationId, Markdown = Generated,
            Content = """{"headline":"generated headline"}""", Origin = DataOrigin.Live, CreatedAt = DateTimeOffset.UtcNow
        });
        await db.SaveChangesAsync();
        return (owner, projectId, incidentId, reportId);
    }

    private static Task<HttpResponseMessage> SaveAsync(HttpClient client, Guid incidentId, string markdown, string? baseRevisionId) =>
        client.PutAsJsonAsync($"/api/v1/incidents/{incidentId}/report/markdown", new { markdown, baseRevisionId });

    [Fact]
    public async Task An_edit_becomes_the_current_text_and_the_generated_version_is_kept()
    {
        var (owner, _, incidentId, reportId) = await SeedAsync();
        var before = await Ok(await owner.GetAsync($"/api/v1/incidents/{incidentId}/report"));
        Assert.Equal(Generated, before.GetProperty("markdown").GetString());
        Assert.Equal(JsonValueKind.Null, before.GetProperty("revisionId").ValueKind);

        var saved = await Ok(await SaveAsync(owner, incidentId, "# Postmortem\n\nThe cache expired (edited).\n", null));
        var revision = saved.GetProperty("revisionId").GetString();
        Assert.NotNull(revision);
        Assert.Equal("Test User", saved.GetProperty("editedBy").GetString());
        Assert.Equal(1, saved.GetProperty("revisionCount").GetInt32());
        Assert.Equal("generated headline", saved.GetProperty("content").GetProperty("headline").GetString());

        var md = await owner.GetAsync($"/api/v1/incidents/{incidentId}/report.md");
        Assert.StartsWith("# Postmortem", await md.Content.ReadAsStringAsync());
        var original = await owner.GetAsync($"/api/v1/incidents/{incidentId}/report.md?version=generated");
        Assert.Equal(Generated, await original.Content.ReadAsStringAsync());

        await using var db = fixture.CreateDbContext();
        var report = await db.IncidentReports.SingleAsync(r => r.Id == reportId);
        Assert.Equal(Generated, report.Markdown);
        var audit = await db.AuditEvents.Where(a => a.Action == "report.edited" && a.TargetId == reportId.ToString()).SingleAsync();
        Assert.DoesNotContain("cache expired", audit.Details);
    }

    [Fact]
    public async Task A_save_based_on_an_older_version_is_refused()
    {
        var (owner, projectId, incidentId, _) = await SeedAsync();
        var (member, memberId) = await fixture.CreateSignedInClientAsync(null, false, DataOrigin.Live);
        await using (var db = fixture.CreateDbContext())
        {
            db.ProjectMembers.Add(new ProjectMember { ProjectId = projectId, UserId = memberId, Role = ProjectRole.Member });
            await db.SaveChangesAsync();
        }
        var first = await Ok(await SaveAsync(member, incidentId, "Member's version", null));
        var stale = await SaveAsync(owner, incidentId, "Owner's version from the generated text", null);
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        var second = await Ok(await SaveAsync(owner, incidentId, "Owner's version", first.GetProperty("revisionId").GetString()));
        Assert.Equal(2, second.GetProperty("revisionCount").GetInt32());
    }

    [Fact]
    public async Task The_history_lists_every_version_and_an_old_one_can_be_restored()
    {
        var (owner, _, incidentId, _) = await SeedAsync();
        var first = await Ok(await SaveAsync(owner, incidentId, "First edit", null));
        await Ok(await SaveAsync(owner, incidentId, "Second edit", first.GetProperty("revisionId").GetString()));

        var history = (await Ok(await owner.GetAsync($"/api/v1/incidents/{incidentId}/report/revisions"))).EnumerateArray().ToList();
        Assert.Equal(3, history.Count);
        Assert.Equal(JsonValueKind.Null, history[^1].GetProperty("id").ValueKind); // the generated version, last
        Assert.Equal("Second edit".Length, history[0].GetProperty("length").GetInt32());
        var older = await Ok(await owner.GetAsync($"/api/v1/incidents/{incidentId}/report/revisions/{first.GetProperty("revisionId").GetString()}"));
        Assert.Equal("First edit", older.GetProperty("markdown").GetString());
        var generated = await Ok(await owner.GetAsync($"/api/v1/incidents/{incidentId}/report/revisions/generated"));
        Assert.Equal(Generated, generated.GetProperty("markdown").GetString());

        // Restoring is saving the old text as a new version.
        var restored = await Ok(await SaveAsync(owner, incidentId, Generated, history[0].GetProperty("id").GetString()));
        Assert.Equal(Generated, restored.GetProperty("markdown").GetString());
        Assert.Equal(3, restored.GetProperty("revisionCount").GetInt32());
    }

    [Fact]
    public async Task Edits_are_checked_and_private_to_the_project()
    {
        var (owner, _, incidentId, _) = await SeedAsync();
        Assert.Equal(HttpStatusCode.BadRequest, (await SaveAsync(owner, incidentId, new string('x', 200_001), null)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await SaveAsync(owner, incidentId, "   ", null)).StatusCode);
        var (stranger, _) = await fixture.CreateSignedInClientAsync(null, false, DataOrigin.Live);
        Assert.Equal(HttpStatusCode.NotFound, (await SaveAsync(stranger, incidentId, "Not mine", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.GetAsync($"/api/v1/incidents/{incidentId}/report/revisions")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await owner.GetAsync($"/api/v1/incidents/{incidentId}/report/revisions/{Guid.NewGuid()}")).StatusCode);
    }

    [Fact]
    public void A_serialization_failure_is_a_conflict_wherever_it_surfaces()
    {
        var failure = new Npgsql.PostgresException("could not serialize access", "ERROR", "ERROR", Npgsql.PostgresErrorCodes.SerializationFailure);
        Assert.True(HauntOps.Api.Investigations.ReportEndpoints.IsConflict(failure)); // raised by COMMIT
        Assert.True(HauntOps.Api.Investigations.ReportEndpoints.IsConflict(new DbUpdateException("save", failure))); // raised by the INSERT
        Assert.True(HauntOps.Api.Investigations.ReportEndpoints.IsConflict(new InvalidOperationException("wrapped", failure)));
        Assert.False(HauntOps.Api.Investigations.ReportEndpoints.IsConflict(
            new Npgsql.PostgresException("unique", "ERROR", "ERROR", Npgsql.PostgresErrorCodes.UniqueViolation)));
    }
}
