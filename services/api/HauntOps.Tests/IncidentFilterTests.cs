using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HauntOps.Domain;
using Microsoft.EntityFrameworkCore;

namespace HauntOps.Tests;

/// <summary>Incident list filters by source, assignee and date range. Test data only.</summary>
[Collection("postgres")]
public class IncidentFilterTests(PostgresFixture fixture)
{
    private static async Task<string[]> Titles(HttpClient client, string query)
    {
        var list = await client.GetFromJsonAsync<JsonElement>($"/api/v1/incidents?{query}");
        return list.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("title").GetString()!).OrderBy(t => t).ToArray();
    }

    [Fact]
    public async Task The_list_filters_by_source_assignee_and_creation_date()
    {
        var (client, userId) = await fixture.CreateSignedInClientAsync();
        var project = await (await client.PostAsJsonAsync("/api/v1/projects", new { name = "Filters" })).Content.ReadFromJsonAsync<JsonElement>();
        var projectId = project.GetProperty("id").GetGuid();
        async Task<Guid> Create(string title) => (await (await client.PostAsJsonAsync("/api/v1/incidents",
            new { projectId, title, description = "test", severity = "Low" })).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var manual = await Create("manual one");
        var alert = await Create("from alertmanager");
        var detected = await Create("detected from logs");
        var old = await Create("an old one");
        await using (var db = fixture.CreateDbContext())
        {
            await db.Incidents.Where(i => i.Id == alert).ExecuteUpdateAsync(u => u.SetProperty(i => i.Source, "webhook:alertmanager"));
            await db.Incidents.Where(i => i.Id == detected).ExecuteUpdateAsync(u => u.SetProperty(i => i.Source, "auto:logs"));
            await db.Incidents.Where(i => i.Id == old).ExecuteUpdateAsync(u => u.SetProperty(i => i.CreatedAt, DateTimeOffset.UtcNow.AddDays(-40)));
        }
        await client.PatchAsJsonAsync($"/api/v1/incidents/{manual}", new { assigneeId = userId });

        var p = $"projectId={projectId}";
        Assert.Equal(["an old one", "manual one"], await Titles(client, $"{p}&source=manual"));
        Assert.Equal(["from alertmanager"], await Titles(client, $"{p}&source=alerts"));
        Assert.Equal(["detected from logs"], await Titles(client, $"{p}&source=detected"));
        Assert.Equal(["manual one"], await Titles(client, $"{p}&assignee=me"));
        Assert.Equal(3, (await Titles(client, $"{p}&assignee=none")).Length);
        var from = Uri.EscapeDataString(DateTimeOffset.UtcNow.AddDays(-7).ToString("O"));
        Assert.Equal(3, (await Titles(client, $"{p}&createdFrom={from}")).Length);
        var to = Uri.EscapeDataString(DateTimeOffset.UtcNow.AddDays(-30).ToString("O"));
        Assert.Equal(["an old one"], await Titles(client, $"{p}&createdTo={to}"));
    }

    [Fact]
    public async Task Bad_filter_values_are_refused()
    {
        var (client, _) = await fixture.CreateSignedInClientAsync();
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("/api/v1/incidents?source=email")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("/api/v1/incidents?assignee=someone")).StatusCode);
        var a = Uri.EscapeDataString(DateTimeOffset.UtcNow.ToString("O"));
        var b = Uri.EscapeDataString(DateTimeOffset.UtcNow.AddDays(-1).ToString("O"));
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync($"/api/v1/incidents?createdFrom={a}&createdTo={b}")).StatusCode);
    }
}
