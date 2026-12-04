using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HauntOps.Domain;

namespace HauntOps.Tests;

[Collection("postgres")]
public class HypothesisTests(PostgresFixture fixture)
{
    private async Task<(Guid InvestigationId, Guid Supporting, Guid Contradicting)> SeedAsync(HttpClient client)
    {
        var project = await client.PostAsJsonAsync("/api/v1/projects", new { name = "Hypothesis project" });
        var projectId = (await project.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var incident = await client.PostAsJsonAsync("/api/v1/incidents",
            new { projectId, title = "Hypothesis incident", description = "test", severity = "High" });
        var incidentId = (await incident.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var started = await client.PostAsync($"/api/v1/incidents/{incidentId}/investigate", null);
        var investigationId = (await started.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        await using var db = fixture.CreateDbContext();
        Evidence NewEvidence(EvidenceType type) => new()
        {
            Id = Guid.NewGuid(), ProjectId = projectId, IncidentId = incidentId, InvestigationId = investigationId, Type = type,
            Provider = "test", Title = $"{type} (test data)", Summary = "test", Metadata = "{}", Reliability = 0.9m,
            Origin = DataOrigin.Live, CollectedAt = DateTimeOffset.UtcNow
        };
        var supporting = NewEvidence(EvidenceType.Commit);
        var contradicting = NewEvidence(EvidenceType.Log);
        db.Evidence.AddRange(supporting, contradicting);
        Hypothesis NewHypothesis(int rank, string kind, decimal score) => new()
        {
            Id = Guid.NewGuid(), ProjectId = projectId, InvestigationId = investigationId, Rank = rank, Kind = kind,
            Explanation = $"{kind} (test data)", InvestigativeScore = score, ScoreRationale = "test", Status = HypothesisStatus.Proposed,
            Critique = """["single item"]""", MissingEvidence = "[]", Origin = DataOrigin.Live
        };
        var second = NewHypothesis(2, "other_change", 0.9m);
        var first = NewHypothesis(1, "code_change", 1.8m);
        db.Hypotheses.AddRange(second, first);
        db.HypothesisEvidence.AddRange(
            new HypothesisEvidence { HypothesisId = first.Id, EvidenceId = supporting.Id, Relation = EvidenceRelation.Supporting },
            new HypothesisEvidence { HypothesisId = first.Id, EvidenceId = contradicting.Id, Relation = EvidenceRelation.Contradicting });
        await db.SaveChangesAsync();
        return (investigationId, supporting.Id, contradicting.Id);
    }

    [Fact]
    public async Task Hypotheses_are_ranked_with_their_evidence_links()
    {
        var (client, _) = await fixture.CreateSignedInClientAsync();
        var (investigationId, supporting, contradicting) = await SeedAsync(client);

        var list = await client.GetFromJsonAsync<JsonElement>($"/api/v1/investigations/{investigationId}/hypotheses");
        Assert.Equal(["code_change", "other_change"], list.EnumerateArray().Select(h => h.GetProperty("kind").GetString()).ToArray());
        var top = list[0];
        Assert.Equal(1.8m, top.GetProperty("investigativeScore").GetDecimal());
        Assert.Equal(supporting, top.GetProperty("supportingEvidenceIds")[0].GetGuid());
        Assert.Equal(contradicting, top.GetProperty("contradictingEvidenceIds")[0].GetGuid());
        Assert.Equal("single item", top.GetProperty("critique")[0].GetString());
    }

    [Fact]
    public async Task Hypotheses_of_another_users_investigation_are_not_found()
    {
        var (alice, _) = await fixture.CreateSignedInClientAsync();
        var (bob, _) = await fixture.CreateSignedInClientAsync();
        var (investigationId, _, _) = await SeedAsync(alice);
        Assert.Equal(HttpStatusCode.NotFound, (await bob.GetAsync($"/api/v1/investigations/{investigationId}/hypotheses")).StatusCode);
    }
}
