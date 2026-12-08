using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using HauntOps.Domain;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;

namespace HauntOps.Tests;

/// <summary>Prometheus metrics: off without HAUNTOPS_METRICS_TOKEN, bearer-protected, counts only.</summary>
[Collection("postgres")]
public class MetricsTests(PostgresFixture fixture)
{
    private const string Token = "test-metrics-token-0123456789abcdef";

    private static double Value(string body, string series)
    {
        var line = body.Split('\n').Single(l => l.StartsWith(series + " ", StringComparison.Ordinal));
        return double.Parse(line[(series.Length + 1)..], CultureInfo.InvariantCulture);
    }

    [Fact]
    public async Task Metrics_do_not_exist_without_a_token_setting()
    {
        Assert.Equal(HttpStatusCode.NotFound, (await fixture.CreateClient().GetAsync("/metrics")).StatusCode);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("wrong")]
    [InlineData("test-metrics-token-0123456789abcdeX")]
    public async Task Metrics_need_the_token(string? token)
    {
        await using var factory = fixture.WithWebHostBuilder(b => b.UseSetting("HAUNTOPS_METRICS_TOKEN", Token));
        var client = factory.CreateClient();
        if (token is not null) client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/metrics")).StatusCode);
    }

    [Fact]
    public async Task Metrics_report_counts_from_the_database_and_nothing_identifying()
    {
        var (session, _) = await fixture.CreateSignedInClientAsync(null, false, DataOrigin.Live);
        var project = (await (await session.PostAsJsonAsync("/api/v1/projects", new { name = "Metrics project" })).Content.ReadFromJsonAsync<System.Text.Json.JsonElement>())
            .GetProperty("id").GetString();
        const string title = "Secret-looking incident title for metrics";
        Assert.True((await session.PostAsJsonAsync("/api/v1/incidents", new { projectId = project, title, description = "test data", severity = "Low" })).IsSuccessStatusCode);

        await using var factory = fixture.WithWebHostBuilder(b => b.UseSetting("HAUNTOPS_METRICS_TOKEN", Token));
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token);
        var response = await client.GetAsync("/metrics");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/plain", response.Content.Headers.ContentType!.MediaType);
        var body = await response.Content.ReadAsStringAsync();

        await using var db = fixture.CreateDbContext();
        Assert.Contains("# TYPE hauntops_incidents_open gauge", body);
        Assert.Equal(await db.Incidents.CountAsync(i => i.Status != IncidentStatus.Resolved), Value(body, "hauntops_incidents_open"));
        Assert.Equal(await db.InvestigationJobs.CountAsync(j => j.Status == JobStatus.DeadLettered), Value(body, "hauntops_jobs{status=\"DeadLettered\"}"));
        Assert.Equal(await db.OutboxMessages.CountAsync(o => o.PublishedAt == null), Value(body, "hauntops_outbox_pending"));
        Assert.Contains("hauntops_workers_alive ", body);
        Assert.Contains("hauntops_build_info{version=", body);
        Assert.DoesNotContain(title, body);
        Assert.DoesNotContain("@example.test", body);
    }
}
