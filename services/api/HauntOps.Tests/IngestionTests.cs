using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using HauntOps.Api.Ingestion;
using HauntOps.Domain;
using Microsoft.EntityFrameworkCore;

namespace HauntOps.Tests;

[Collection("postgres")]
public class IngestionTests(PostgresFixture fixture)
{
    private static async Task<Guid> ProjectAsync(HttpClient client)
    {
        var r = await client.PostAsJsonAsync("/api/v1/projects", new { name = "Ingestion project" });
        return (await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private static async Task<string> TokenAsync(HttpClient owner, Guid projectId)
    {
        var r = await owner.PostAsJsonAsync($"/api/v1/projects/{projectId}/tokens", new { name = "collector" });
        Assert.Equal(HttpStatusCode.Created, r.StatusCode);
        return (await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("value").GetString()!;
    }

    private HttpClient Anonymous(string? token = null)
    {
        var c = fixture.CreateClient();
        if (token is not null) c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return c;
    }

    private static object LogBatch(string recordId) => new
    {
        source = "collector-test",
        records = new[] { new { recordId, timestamp = DateTimeOffset.UtcNow.AddMinutes(-1), level = "error", service = "billing", message = "boom (test data)" } }
    };

    [Fact]
    public async Task A_project_token_is_shown_once_stored_as_a_hash_and_ingests_logs_for_its_project_only()
    {
        var (owner, _) = await fixture.CreateSignedInClientAsync();
        var projectId = await ProjectAsync(owner);
        var otherProject = await ProjectAsync(owner);
        var token = await TokenAsync(owner, projectId);
        Assert.StartsWith(IngestionCredentials.TokenPrefix, token);

        var listed = await owner.GetStringAsync($"/api/v1/projects/{projectId}/tokens");
        Assert.DoesNotContain(token, listed);
        await using (var db = fixture.CreateDbContext())
            Assert.Equal(IngestionCredentials.Hash(token), (await db.ApiTokens.SingleAsync(t => t.ProjectId == projectId)).TokenHash);

        Assert.Equal(HttpStatusCode.OK, (await Anonymous(token).PostAsJsonAsync($"/api/v1/projects/{projectId}/logs", LogBatch("t-1"))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Anonymous(token).PostAsJsonAsync($"/api/v1/projects/{otherProject}/logs", LogBatch("t-2"))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Anonymous("hops_not-a-real-token").PostAsJsonAsync($"/api/v1/projects/{projectId}/logs", LogBatch("t-3"))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Anonymous().PostAsJsonAsync($"/api/v1/projects/{projectId}/logs", LogBatch("t-4"))).StatusCode);

        var tokenId = (await owner.GetFromJsonAsync<JsonElement>($"/api/v1/projects/{projectId}/tokens"))[0].GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.NoContent, (await owner.DeleteAsync($"/api/v1/projects/{projectId}/tokens/{tokenId}")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Anonymous(token).PostAsJsonAsync($"/api/v1/projects/{projectId}/logs", LogBatch("t-5"))).StatusCode);

        await using var check = fixture.CreateDbContext();
        Assert.Equal(1, await check.LogRecords.CountAsync(l => l.ProjectId == projectId));
        Assert.Equal(0, await check.LogRecords.CountAsync(l => l.ProjectId == otherProject));
    }

    [Fact]
    public async Task Only_owners_manage_tokens_and_secrets()
    {
        var (owner, _) = await fixture.CreateSignedInClientAsync();
        var (member, memberId) = await fixture.CreateSignedInClientAsync();
        var (stranger, _) = await fixture.CreateSignedInClientAsync();
        var projectId = await ProjectAsync(owner);
        await using (var db = fixture.CreateDbContext())
        {
            db.ProjectMembers.Add(new ProjectMember { ProjectId = projectId, UserId = memberId, Role = ProjectRole.Member });
            await db.SaveChangesAsync();
        }
        Assert.Equal(HttpStatusCode.Forbidden, (await member.PostAsJsonAsync($"/api/v1/projects/{projectId}/tokens", new { name = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await member.PostAsync($"/api/v1/projects/{projectId}/webhook-secret", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.GetAsync($"/api/v1/projects/{projectId}/tokens")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.GetAsync($"/api/v1/projects/{projectId}/webhook-secret")).StatusCode);
        // Members can still send logs with their session.
        Assert.Equal(HttpStatusCode.OK, (await member.PostAsJsonAsync($"/api/v1/projects/{projectId}/logs", LogBatch("m-1"))).StatusCode);
    }

    [Fact]
    public async Task Otlp_json_logs_are_mapped_and_a_retried_export_is_not_stored_twice()
    {
        var (owner, _) = await fixture.CreateSignedInClientAsync();
        var projectId = await ProjectAsync(owner);
        var token = await TokenAsync(owner, projectId);
        var nanos = (DateTimeOffset.UtcNow.AddMinutes(-2).ToUnixTimeMilliseconds() * 1_000_000).ToString();
        var export = """
        {"resourceLogs":[{"resource":{"attributes":[{"key":"service.name","value":{"stringValue":"checkout"}},
                                                    {"key":"deployment.environment","value":{"stringValue":"test"}}]},
          "scopeLogs":[{"logRecords":[
            {"timeUnixNano":"NANOS","severityNumber":17,"severityText":"ERROR","body":{"stringValue":"payment declined (test data)"},
             "traceId":"5b8efff798038103d269b633813fc60c","spanId":"eee19b7ec3c1b174",
             "attributes":[{"key":"http.request_id","value":{"stringValue":"req-42"}},{"key":"retry","value":{"intValue":"2"}}]},
            {"observedTimeUnixNano":NANOS,"severityText":"warning","body":{"kvlistValue":{"values":[{"key":"event","value":{"stringValue":"slow"}}]}}}
          ]}]}]}
        """.Replace("NANOS", nanos);
        HttpResponseMessage Post() => Anonymous(token).PostAsync($"/api/v1/projects/{projectId}/otlp/v1/logs",
            new StringContent(export, Encoding.UTF8, "application/json")).Result;

        var first = Post();
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal("{}", await first.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.OK, Post().StatusCode); // exporter retry

        await using var db = fixture.CreateDbContext();
        var rows = await db.LogRecords.Where(l => l.ProjectId == projectId).OrderBy(l => l.Level).ToListAsync();
        Assert.Equal(2, rows.Count);
        var error = rows.Single(r => r.Level == LogSeverity.Error);
        Assert.Equal("checkout", error.Service);
        Assert.Equal("payment declined (test data)", error.Message);
        Assert.Equal("req-42", error.RequestId);
        Assert.Equal("5b8efff798038103d269b633813fc60c", error.TraceId);
        using (var attributes = JsonDocument.Parse(error.Attributes))
        {
            Assert.Equal("test", attributes.RootElement.GetProperty("resource.deployment.environment").GetString());
            Assert.Equal(2, attributes.RootElement.GetProperty("retry").GetInt64());
            Assert.Equal("eee19b7ec3c1b174", attributes.RootElement.GetProperty("spanId").GetString());
        }
        var warn = rows.Single(r => r.Level == LogSeverity.Warn);
        Assert.Equal("""{"event":"slow"}""", warn.Message);

        var protobuf = await Anonymous(token).PostAsync($"/api/v1/projects/{projectId}/otlp/v1/logs",
            new ByteArrayContent([0x0a, 0x00]) { Headers = { ContentType = new MediaTypeHeaderValue("application/x-protobuf") } });
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, protobuf.StatusCode);
    }

    private async Task<(Guid ProjectId, string Secret, HttpClient Owner)> WebhookProjectAsync()
    {
        var (owner, _) = await fixture.CreateSignedInClientAsync();
        var projectId = await ProjectAsync(owner);
        await owner.PostAsJsonAsync($"/api/v1/projects/{projectId}/services", new { name = "billing" });
        var created = await owner.PostAsync($"/api/v1/projects/{projectId}/webhook-secret", null);
        Assert.Equal(HttpStatusCode.OK, created.StatusCode);
        var secret = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("value").GetString()!;
        return (projectId, secret, owner);
    }

    private Task<HttpResponseMessage> SendAlert(Guid projectId, string secret, string body, DateTimeOffset? at = null, string? signature = null)
    {
        var timestamp = (at ?? DateTimeOffset.UtcNow).ToUnixTimeSeconds().ToString();
        var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/webhooks/alerts/{projectId}")
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        };
        request.Headers.Add("X-HauntOps-Timestamp", timestamp);
        request.Headers.Add("X-HauntOps-Signature", signature ?? AlertWebhookEndpoints.Sign(secret, timestamp, Encoding.UTF8.GetBytes(body)));
        return fixture.CreateClient().SendAsync(request);
    }

    [Fact]
    public async Task A_signed_alert_creates_one_incident_and_repeats_return_it()
    {
        var (projectId, secret, owner) = await WebhookProjectAsync();
        var body = """{"title":"Error rate above 5% (test data)","severity":"Critical","service":"billing","source":"alertmanager","idempotencyKey":"alert-1","labels":{"env":"test"}}""";

        var created = await SendAlert(projectId, secret, body);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var incidentId = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("incidentId").GetGuid();
        var repeat = await SendAlert(projectId, secret, body);
        Assert.Equal(HttpStatusCode.OK, repeat.StatusCode);
        Assert.Equal(incidentId, (await repeat.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("incidentId").GetGuid());

        var incident = await owner.GetFromJsonAsync<JsonElement>($"/api/v1/incidents/{incidentId}");
        Assert.Equal("Critical", incident.GetProperty("severity").GetString());
        Assert.Equal("billing", incident.GetProperty("serviceName").GetString());
        Assert.Equal("webhook:alertmanager", incident.GetProperty("source").GetString());
        Assert.Contains("- env: test", incident.GetProperty("description").GetString());
        Assert.Equal("Live", incident.GetProperty("origin").GetString());
        var status = await owner.GetFromJsonAsync<JsonElement>($"/api/v1/projects/{projectId}/webhook-secret");
        Assert.True(status.GetProperty("lastUsedAt").ValueKind == JsonValueKind.String);
        Assert.DoesNotContain(secret, status.GetRawText());
    }

    [Fact]
    public async Task Unsigned_tampered_stale_and_unknown_project_alerts_are_rejected_alike()
    {
        var (projectId, secret, _) = await WebhookProjectAsync();
        const string body = """{"title":"x","severity":"Low"}""";
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAlert(projectId, secret, body, signature: "sha256=00")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAlert(projectId, "wrong-secret", body)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAlert(projectId, secret, body, at: DateTimeOffset.UtcNow.AddMinutes(-10))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAlert(Guid.NewGuid(), secret, body)).StatusCode);
        // Signed with the right secret, but the body changed after signing.
        var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString();
        var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/webhooks/alerts/{projectId}")
        {
            Content = new StringContent("""{"title":"changed","severity":"Low"}""", Encoding.UTF8, "application/json")
        };
        request.Headers.Add("X-HauntOps-Timestamp", timestamp);
        request.Headers.Add("X-HauntOps-Signature", AlertWebhookEndpoints.Sign(secret, timestamp, Encoding.UTF8.GetBytes(body)));
        Assert.Equal(HttpStatusCode.Unauthorized, (await fixture.CreateClient().SendAsync(request)).StatusCode);

        // Signed correctly but invalid: a validation error, and nothing stored.
        Assert.Equal(HttpStatusCode.BadRequest, (await SendAlert(projectId, secret, """{"title":"x","severity":"Severe"}""")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await SendAlert(projectId, secret, """{"title":"x","severity":"Low","extra":1}""")).StatusCode);
        await using var db = fixture.CreateDbContext();
        Assert.Equal(0, await db.Incidents.CountAsync(i => i.ProjectId == projectId));
    }

    [Fact]
    public async Task Rotating_the_secret_invalidates_the_old_one()
    {
        var (projectId, secret, owner) = await WebhookProjectAsync();
        var rotated = (await (await owner.PostAsync($"/api/v1/projects/{projectId}/webhook-secret", null)).Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("value").GetString()!;
        const string body = """{"title":"rotation check (test data)","severity":"Low"}""";
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAlert(projectId, secret, body)).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await SendAlert(projectId, rotated, body)).StatusCode);
    }

    [Fact]
    public async Task An_alert_whose_description_and_labels_do_not_fit_is_a_validation_error_not_a_server_error()
    {
        var (projectId, secret, _) = await WebhookProjectAsync();
        var labels = string.Join(",", Enumerable.Range(0, 30).Select(i => $"\"label-{i:00}\":\"{new string('v', 500)}\""));
        var body = "{\"title\":\"oversized alert (test data)\",\"severity\":\"Low\",\"description\":\""
            + new string('d', 19_000) + "\",\"labels\":{" + labels + "}}";

        var response = await SendAlert(projectId, secret, body);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("labels together", await response.Content.ReadAsStringAsync());
        await using var db = fixture.CreateDbContext();
        Assert.Equal(0, await db.Incidents.CountAsync(i => i.ProjectId == projectId));
    }
}
