using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HauntOps.Domain;

namespace HauntOps.Tests;

/// <summary>The administrators' status page and the OpenAPI description.</summary>
[Collection("postgres")]
public class StatusAndOpenApiTests(PostgresFixture fixture)
{
    [Fact]
    public async Task The_status_page_shows_workers_jobs_model_and_version_to_administrators_only()
    {
        var (user, _) = await fixture.CreateSignedInClientAsync();
        Assert.Equal(HttpStatusCode.Forbidden, (await user.GetAsync("/api/v1/admin/status")).StatusCode);

        await using (var db = fixture.CreateDbContext())
        {
            db.WorkerHeartbeats.Add(new WorkerHeartbeat { WorkerId = $"fresh-{Guid.NewGuid():N}", Version = "0.2.0", ModelMode = "replay",
                SandboxReachable = true, StartedAt = DateTimeOffset.UtcNow.AddHours(-1), SeenAt = DateTimeOffset.UtcNow });
            db.WorkerHeartbeats.Add(new WorkerHeartbeat { WorkerId = $"stale-{Guid.NewGuid():N}", Version = "0.2.0", ModelMode = "live",
                SandboxReachable = false, StartedAt = DateTimeOffset.UtcNow.AddHours(-2), SeenAt = DateTimeOffset.UtcNow.AddMinutes(-10) });
            await db.SaveChangesAsync();
        }
        var (admin, _) = await fixture.CreateSignedInClientAsync(isAdmin: true);
        var status = await admin.GetFromJsonAsync<JsonElement>("/api/v1/admin/status");
        Assert.False(string.IsNullOrEmpty(status.GetProperty("version").GetString()));
        var workers = status.GetProperty("workers").EnumerateArray().ToList();
        Assert.Contains(workers, w => w.GetProperty("workerId").GetString()!.StartsWith("fresh-") && w.GetProperty("healthy").GetBoolean());
        Assert.Contains(workers, w => w.GetProperty("workerId").GetString()!.StartsWith("stale-") && !w.GetProperty("healthy").GetBoolean());
        Assert.True(status.GetProperty("jobs").TryGetProperty("DeadLettered", out _));
        Assert.Equal("environment", status.GetProperty("model").GetProperty("source").GetString());
        Assert.True(status.GetProperty("encryptionKeyConfigured").GetBoolean());

        var config = await fixture.CreateClient().GetFromJsonAsync<JsonElement>("/api/v1/config");
        Assert.Equal(status.GetProperty("version").GetString(), config.GetProperty("version").GetString());
    }

    [Fact]
    public async Task The_openapi_description_needs_a_session_and_lists_the_endpoints()
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await fixture.CreateClient().GetAsync("/api/openapi/v1.json")).StatusCode);
        var (user, _) = await fixture.CreateSignedInClientAsync();
        var doc = await user.GetFromJsonAsync<JsonElement>("/api/openapi/v1.json");
        var paths = doc.GetProperty("paths").EnumerateObject().Select(p => p.Name).ToList();
        Assert.Contains("/api/v1/incidents", paths);
        Assert.Contains("/api/v1/projects/{id}", paths);
        Assert.Contains("/api/v1/admin/model", paths);
    }
}
