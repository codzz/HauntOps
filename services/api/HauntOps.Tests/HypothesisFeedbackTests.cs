using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HauntOps.Domain;
using Microsoft.EntityFrameworkCore;

namespace HauntOps.Tests;

/// <summary>Verdicts on hypotheses ("this was the cause") and the accuracy figure built from them. Test data only.</summary>
[Collection("postgres")]
public class HypothesisFeedbackTests(PostgresFixture fixture)
{
    /// <summary>A project with one investigation and three ranked hypotheses; returns their ids by rank.</summary>
    private async Task<(Guid ProjectId, Guid InvestigationId, Guid[] ByRank)> SeedAsync(HttpClient client)
    {
        var project = await (await client.PostAsJsonAsync("/api/v1/projects", new { name = "Feedback project" })).Content.ReadFromJsonAsync<JsonElement>();
        var projectId = project.GetProperty("id").GetGuid();
        var incident = await (await client.PostAsJsonAsync("/api/v1/incidents",
            new { projectId, title = "Feedback incident", description = "test", severity = "High" })).Content.ReadFromJsonAsync<JsonElement>();
        var investigation = await (await client.PostAsync($"/api/v1/incidents/{incident.GetProperty("id").GetGuid()}/investigate", null))
            .Content.ReadFromJsonAsync<JsonElement>();
        var investigationId = investigation.GetProperty("id").GetGuid();
        var ids = new[] { Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid() };
        await using var db = fixture.CreateDbContext();
        for (var i = 0; i < 3; i++)
            db.Hypotheses.Add(new Hypothesis
            {
                Id = ids[i], ProjectId = projectId, InvestigationId = investigationId, Rank = i + 1, Kind = "code_change",
                Explanation = $"cause {i + 1} (test data)", InvestigativeScore = 3 - i, ScoreRationale = "test", Origin = DataOrigin.Live
            });
        await db.SaveChangesAsync();
        return (projectId, investigationId, ids);
    }

    [Fact]
    public async Task A_member_marks_a_hypothesis_as_the_cause_and_it_shows_with_the_hypothesis()
    {
        var (client, _) = await fixture.CreateSignedInClientAsync();
        var (_, investigationId, ids) = await SeedAsync(client);

        Assert.Equal(HttpStatusCode.NoContent, (await client.PutAsJsonAsync($"/api/v1/hypotheses/{ids[1]}/feedback",
            new { verdict = "Confirmed", note = "The migration dropped the index" })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PutAsJsonAsync($"/api/v1/hypotheses/{ids[0]}/feedback", new { verdict = "Rejected" })).StatusCode);

        var list = await client.GetFromJsonAsync<JsonElement>($"/api/v1/investigations/{investigationId}/hypotheses");
        var second = list.EnumerateArray().Single(h => h.GetProperty("id").GetGuid() == ids[1]);
        Assert.Equal("Confirmed", second.GetProperty("feedback").GetProperty("verdict").GetString());
        Assert.Equal("The migration dropped the index", second.GetProperty("feedback").GetProperty("note").GetString());
        Assert.Equal("Test User", second.GetProperty("feedback").GetProperty("givenBy").GetString());
        var third = list.EnumerateArray().Single(h => h.GetProperty("id").GetGuid() == ids[2]);
        Assert.Equal(JsonValueKind.Null, third.GetProperty("feedback").ValueKind);

        // A verdict can be cleared again.
        await client.PutAsJsonAsync($"/api/v1/hypotheses/{ids[1]}/feedback", new { verdict = (string?)null });
        await using var db = fixture.CreateDbContext();
        Assert.False(await db.HypothesisFeedback.AnyAsync(f => f.HypothesisId == ids[1]));
        Assert.True(await db.AuditEvents.AnyAsync(a => a.Action == "hypothesis.feedback" && a.TargetId == ids[0].ToString()));
    }

    [Fact]
    public async Task Verdicts_are_validated_and_strangers_get_404()
    {
        var (client, _) = await fixture.CreateSignedInClientAsync();
        var (stranger, _) = await fixture.CreateSignedInClientAsync();
        var (_, _, ids) = await SeedAsync(client);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync($"/api/v1/hypotheses/{ids[0]}/feedback", new { verdict = "Maybe" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.PutAsJsonAsync($"/api/v1/hypotheses/{ids[0]}/feedback", new { verdict = "Confirmed" })).StatusCode);
    }

    [Fact]
    public async Task Accuracy_counts_investigations_by_where_the_confirmed_cause_was_ranked()
    {
        var (client, _) = await fixture.CreateSignedInClientAsync();
        var (projectId, _, top) = await SeedAsync(client);       // first-ranked confirmed
        var (_, _, third) = await SeedAsync(client);              // third-ranked confirmed
        var (_, _, none) = await SeedAsync(client);               // all rejected
        await SeedAsync(client);                                   // no verdicts: not judged
        await client.PutAsJsonAsync($"/api/v1/hypotheses/{top[0]}/feedback", new { verdict = "Confirmed" });
        await client.PutAsJsonAsync($"/api/v1/hypotheses/{third[2]}/feedback", new { verdict = "Confirmed" });
        await client.PutAsJsonAsync($"/api/v1/hypotheses/{third[0]}/feedback", new { verdict = "Rejected" });
        await client.PutAsJsonAsync($"/api/v1/hypotheses/{none[0]}/feedback", new { verdict = "Rejected" });

        // Each SeedAsync made its own project, so the caller's total spans them; one project alone is a subset.
        var all = await client.GetFromJsonAsync<JsonElement>("/api/v1/insights/accuracy");
        Assert.Equal(3, all.GetProperty("judged").GetInt32());
        Assert.Equal(1, all.GetProperty("topHypothesisConfirmed").GetInt32());
        Assert.Equal(2, all.GetProperty("confirmedInTopThree").GetInt32());
        Assert.Equal(1, all.GetProperty("noneConfirmed").GetInt32());
        var one = await client.GetFromJsonAsync<JsonElement>($"/api/v1/insights/accuracy?projectId={projectId}");
        Assert.Equal(1, one.GetProperty("judged").GetInt32());
    }
}
