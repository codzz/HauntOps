using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HauntOps.Domain;

namespace HauntOps.Tests;

/// <summary>
/// Model usage and cost reports over the rows the worker writes (one per live model call). Rows here are test data.
/// </summary>
[Collection("postgres")]
public class ModelUsageTests(PostgresFixture fixture)
{
    private static async Task<JsonElement> Ok(HttpResponseMessage r)
    {
        Assert.True(r.IsSuccessStatusCode, $"{(int)r.StatusCode}: {await r.Content.ReadAsStringAsync()}");
        return await r.Content.ReadFromJsonAsync<JsonElement>();
    }

    private async Task<(HttpClient Owner, Guid Project)> ProjectAsync()
    {
        var (owner, _) = await fixture.CreateSignedInClientAsync(null, false, DataOrigin.Live);
        var id = (await Ok(await owner.PostAsJsonAsync("/api/v1/projects", new { name = "Usage project" }))).GetProperty("id").GetGuid();
        return (owner, id);
    }

    private async Task UsageAsync(Guid project, params (string Model, string? Profile, int? In, int? Out, decimal? Cost, int DaysAgo)[] rows)
    {
        await using var db = fixture.CreateDbContext();
        foreach (var r in rows)
            db.ModelUsage.Add(new ModelUsage
            {
                Id = Guid.NewGuid(), ProjectId = project, Agent = "triage", Provider = "openai-compatible", Model = r.Model, ProfileName = r.Profile,
                InputTokens = r.In, OutputTokens = r.Out, Cost = r.Cost, CreatedAt = DateTimeOffset.UtcNow.AddDays(-r.DaysAgo)
            });
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task A_project_report_sums_calls_tokens_and_cost_and_counts_unknown_costs_apart()
    {
        var (owner, project) = await ProjectAsync();
        await UsageAsync(project,
            ("model-a", null, 1000, 200, 0.004m, 1),
            ("model-a", null, 500, 100, 0.002m, 2),
            ("model-b", "Backup", 300, null, null, 3),
            ("model-a", null, 9999, 9999, 9m, 40)); // outside the 30-day window

        var report = await Ok(await owner.GetAsync($"/api/v1/projects/{project}/model/usage?days=30"));
        var totals = report.GetProperty("totals");
        Assert.Equal(3, totals.GetProperty("calls").GetInt32());
        Assert.Equal(1800, totals.GetProperty("inputTokens").GetInt64());
        Assert.Equal(300, totals.GetProperty("outputTokens").GetInt64());
        Assert.Equal(0.006m, totals.GetProperty("cost").GetDecimal());
        Assert.Equal(1, totals.GetProperty("callsWithoutCost").GetInt32());

        var byModel = report.GetProperty("byModel").EnumerateArray().ToList();
        Assert.Equal(["model-a", "model-b"], byModel.Select(m => m.GetProperty("model").GetString()));
        Assert.Equal(2, byModel[0].GetProperty("calls").GetInt32());
        Assert.Equal("Backup", byModel[1].GetProperty("profileName").GetString());
        Assert.Equal(JsonValueKind.Null, byModel[1].GetProperty("cost").ValueKind); // no known cost at all: unknown, not zero

        var longer = await Ok(await owner.GetAsync($"/api/v1/projects/{project}/model/usage?days=60"));
        Assert.Equal(4, longer.GetProperty("totals").GetProperty("calls").GetInt32());
    }

    [Fact]
    public async Task A_project_report_is_for_members_only_and_the_window_is_checked()
    {
        var (owner, project) = await ProjectAsync();
        var (stranger, _) = await fixture.CreateSignedInClientAsync(null, false, DataOrigin.Live);
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.GetAsync($"/api/v1/projects/{project}/model/usage")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.GetAsync($"/api/v1/projects/{project}/model/usage?days=0")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.GetAsync($"/api/v1/projects/{project}/model/usage?days=366")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await fixture.CreateClient().GetAsync($"/api/v1/projects/{project}/model/usage")).StatusCode);
    }

    [Fact]
    public async Task The_installation_report_is_for_administrators_and_breaks_usage_down_by_project()
    {
        var (owner, project) = await ProjectAsync();
        var (_, other) = await ProjectAsync();
        await UsageAsync(project, ("model-x", null, 10, 5, 0.5m, 0), ("model-x", null, 10, 5, 0.25m, 0));
        await UsageAsync(other, ("model-x", null, 1, 1, null, 0));

        Assert.Equal(HttpStatusCode.Forbidden, (await owner.GetAsync("/api/v1/admin/model/usage")).StatusCode);
        var admin = (await fixture.CreateSignedInClientAsync(isAdmin: true)).Client;
        var report = await Ok(await admin.GetAsync("/api/v1/admin/model/usage?days=7"));
        var rows = report.GetProperty("byProject").EnumerateArray().ToList();
        var mine = rows.Single(r => r.GetProperty("projectId").GetGuid() == project);
        Assert.Equal("Usage project", mine.GetProperty("projectName").GetString());
        Assert.Equal(2, mine.GetProperty("calls").GetInt32());
        Assert.Equal(0.75m, mine.GetProperty("cost").GetDecimal());
        var theirs = rows.Single(r => r.GetProperty("projectId").GetGuid() == other);
        Assert.Equal(1, theirs.GetProperty("callsWithoutCost").GetInt32());
        Assert.True(report.GetProperty("totals").GetProperty("calls").GetInt32() >= 3);
        Assert.Equal(7, report.GetProperty("days").GetInt32());
    }
}
