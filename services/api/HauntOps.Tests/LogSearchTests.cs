using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HauntOps.Domain;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;

namespace HauntOps.Tests;

/// <summary>Searching a project's stored log records. Test data only.</summary>
[Collection("postgres")]
public class LogSearchTests(PostgresFixture fixture)
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;

    private async Task<(HttpClient Client, Guid ProjectId)> ProjectAsync()
    {
        var (client, _) = await fixture.CreateSignedInClientAsync();
        var project = await (await client.PostAsJsonAsync("/api/v1/projects", new { name = "Log search" })).Content.ReadFromJsonAsync<JsonElement>();
        return (client, project.GetProperty("id").GetGuid());
    }

    private async Task StoreAsync(Guid projectId, params LogRecord[] records)
    {
        await using var db = fixture.CreateDbContext();
        foreach (var r in records)
        {
            r.Id = Guid.NewGuid();
            r.ProjectId = projectId;
            r.Source = "test";
            r.IngestedAt = Now;
        }
        db.LogRecords.AddRange(records);
        await db.SaveChangesAsync();
    }

    private static LogRecord Log(string message, double minutesAgo = 5, LogSeverity level = LogSeverity.Info, string service = "shop", string? requestId = null, bool pulled = false) =>
        new() { Message = message, LoggedAt = Now.AddMinutes(-minutesAgo), Level = level, Service = service, RequestId = requestId, Pulled = pulled };

    private static async Task<JsonElement> SearchAsync(HttpClient client, Guid projectId, string query = "")
    {
        var response = await client.GetAsync($"/api/v1/projects/{projectId}/logs{query}");
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static string[] Messages(JsonElement page) => [.. page.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("message").GetString()!)];

    [Fact]
    public async Task Records_are_found_by_text_service_level_and_time_newest_first()
    {
        var (client, projectId) = await ProjectAsync();
        await StoreAsync(projectId,
            Log("Payment FAILED for 100% of orders", 10, LogSeverity.Error, "billing", "req-7"),
            Log("payment failed again", 5, LogSeverity.Fatal),
            Log("payment ok", 3),
            Log("payment failed last week", 7 * 24 * 60, LogSeverity.Error),
            Log("read from a connected source", 4, LogSeverity.Warn, pulled: true));

        Assert.Equal(["payment ok", "read from a connected source", "payment failed again", "Payment FAILED for 100% of orders"], Messages(await SearchAsync(client, projectId)));
        Assert.Equal(["payment failed again", "Payment FAILED for 100% of orders"], Messages(await SearchAsync(client, projectId, "?q=payment%20failed")));
        Assert.Equal(["Payment FAILED for 100% of orders"], Messages(await SearchAsync(client, projectId, "?q=100%25%20of")));
        Assert.Empty(Messages(await SearchAsync(client, projectId, "?q=1_0%25")));
        Assert.Equal(["Payment FAILED for 100% of orders"], Messages(await SearchAsync(client, projectId, "?q=req-7")));
        Assert.Equal(["Payment FAILED for 100% of orders"], Messages(await SearchAsync(client, projectId, "?service=billing")));
        Assert.Equal(["read from a connected source", "payment failed again", "Payment FAILED for 100% of orders"], Messages(await SearchAsync(client, projectId, "?level=warn")));
        var from = Uri.EscapeDataString(Now.AddDays(-8).ToString("O"));
        var to = Uri.EscapeDataString(Now.AddDays(-6).ToString("O"));
        Assert.Equal(["payment failed last week"], Messages(await SearchAsync(client, projectId, $"?from={from}&to={to}")));

        var item = (await SearchAsync(client, projectId, "?service=billing")).GetProperty("items")[0];
        Assert.Equal("error", item.GetProperty("level").GetString());
        Assert.Equal("req-7", item.GetProperty("requestId").GetString());
    }

    [Fact]
    public async Task A_renamed_services_older_records_are_found_under_its_new_name()
    {
        var (client, projectId) = await ProjectAsync();
        await using (var db = fixture.CreateDbContext())
        {
            db.ProjectServices.Add(new ProjectService { Id = Guid.NewGuid(), ProjectId = projectId, Name = "invoices", PreviousNames = ["billing"] });
            await db.SaveChangesAsync();
        }
        await StoreAsync(projectId, Log("before the rename", 9, service: "billing"), Log("after the rename", 5, service: "invoices"), Log("other"));
        Assert.Equal(["after the rename", "before the rename"], Messages(await SearchAsync(client, projectId, "?service=invoices")));
        Assert.Equal(["before the rename"], Messages(await SearchAsync(client, projectId, "?service=billing")));
    }

    [Fact]
    public async Task Pages_cover_every_record_once_also_when_times_are_equal()
    {
        var (client, projectId) = await ProjectAsync();
        await StoreAsync(projectId, [.. Enumerable.Range(0, 7).Select(i => Log($"same time {i}", 5)), Log("older", 9)]);
        var seen = new List<string>();
        string? cursor = null;
        var pages = 0;
        do
        {
            var page = await SearchAsync(client, projectId, "?take=3" + (cursor is null ? "" : $"&cursor={Uri.EscapeDataString(cursor)}"));
            seen.AddRange(Messages(page));
            cursor = page.GetProperty("nextCursor").GetString();
        } while (cursor is not null && ++pages < 10);
        Assert.Equal(8, seen.Count);
        Assert.Equal(8, seen.Distinct().Count());
        Assert.Equal("older", seen[^1]);
    }

    [Fact]
    public async Task Secrets_are_redacted_and_cannot_be_found_by_guessing_them()
    {
        var (client, projectId) = await ProjectAsync();
        await StoreAsync(projectId, Log("login failed password=not-a-real-value-1", 5));
        var page = await SearchAsync(client, projectId, "?q=login");
        Assert.DoesNotContain("not-a-real", page.GetRawText());
        Assert.Contains("[REDACTED", Messages(page)[0]);

        var guess = await SearchAsync(client, projectId, "?q=not-a-real");
        Assert.Empty(Messages(guess));
        Assert.Equal(JsonValueKind.Null, guess.GetProperty("nextCursor").ValueKind);
    }

    [Fact]
    public async Task Matches_behind_many_hidden_ones_are_still_found()
    {
        var (client, projectId) = await ProjectAsync();
        await StoreAsync(projectId, [.. Enumerable.Range(0, 30).Select(i => Log($"attempt {i} password=lantern-{i}", 5)), Log("the lantern is lit", 9)]);
        Assert.Equal(["the lantern is lit"], Messages(await SearchAsync(client, projectId, "?q=lantern&take=5")));
    }

    [Fact]
    public async Task Only_members_can_search_a_projects_logs()
    {
        var (_, projectId) = await ProjectAsync();
        await StoreAsync(projectId, Log("private"));
        var (stranger, _) = await fixture.CreateSignedInClientAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.GetAsync($"/api/v1/projects/{projectId}/logs")).StatusCode);
        // The same answer with a bad filter, so nothing about the project is revealed.
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.GetAsync($"/api/v1/projects/{projectId}/logs?take=0")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await fixture.CreateClient().GetAsync($"/api/v1/projects/{projectId}/logs")).StatusCode);
    }

    [Theory]
    [InlineData("level=loud", "level")]
    [InlineData("take=0", "take")]
    [InlineData("take=201", "take")]
    [InlineData("cursor=nonsense", "cursor")]
    [InlineData("from=2026-01-02T00:00:00Z&to=2026-01-01T00:00:00Z", "from")]
    [InlineData("from=2026-01-01T00:00:00Z&to=2026-03-01T00:00:00Z", "from")]
    public async Task Bad_filters_are_refused_by_name(string query, string field)
    {
        var (client, projectId) = await ProjectAsync();
        var response = await client.GetAsync($"/api/v1/projects/{projectId}/logs?{query}");
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.True((await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("errors").TryGetProperty(field, out _));
    }

    [Fact]
    public async Task A_search_that_takes_too_long_is_stopped_with_advice()
    {
        var (client, projectId) = await ProjectAsync();
        await using var factory = fixture.WithWebHostBuilder(b => b.UseSetting("Logs:SearchTimeoutSeconds", "1"));
        using var slow = factory.CreateClient();
        slow.DefaultRequestHeaders.Add("Cookie", fixture.SessionCookieFor(client));
        await using var db = fixture.CreateDbContext();
        await using var tx = await db.Database.BeginTransactionAsync();
        await db.Database.ExecuteSqlRawAsync("LOCK TABLE log_records IN ACCESS EXCLUSIVE MODE");
        var response = await slow.GetAsync($"/api/v1/projects/{projectId}/logs");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Contains("shorter time range", await response.Content.ReadAsStringAsync());
    }
}
