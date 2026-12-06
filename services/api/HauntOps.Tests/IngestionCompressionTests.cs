using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace HauntOps.Tests;

/// <summary>
/// Compressed bodies (the OpenTelemetry Collector sends gzip by default), long log lines, and OTLP records with
/// impossible timestamps rejected one by one instead of with the whole export. Test data only.
/// </summary>
[Collection("postgres")]
public class IngestionCompressionTests(PostgresFixture fixture)
{
    private async Task<(Guid ProjectId, string Token)> SetupAsync()
    {
        var (owner, _) = await fixture.CreateSignedInClientAsync();
        var project = await (await owner.PostAsJsonAsync("/api/v1/projects", new { name = "Compressed logs" })).Content.ReadFromJsonAsync<JsonElement>();
        var id = project.GetProperty("id").GetGuid();
        var token = await (await owner.PostAsJsonAsync($"/api/v1/projects/{id}/tokens", new { name = "collector" })).Content.ReadFromJsonAsync<JsonElement>();
        return (id, token.GetProperty("value").GetString()!);
    }

    private static byte[] Gzip(string text)
    {
        using var output = new MemoryStream();
        using (var gzip = new GZipStream(output, CompressionLevel.SmallestSize)) gzip.Write(Encoding.UTF8.GetBytes(text));
        return output.ToArray();
    }

    private Task<HttpResponseMessage> PostAsync(string path, string token, string json, bool gzip)
    {
        HttpContent content = gzip ? new ByteArrayContent(Gzip(json)) : new StringContent(json, Encoding.UTF8);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        if (gzip) content.Headers.ContentEncoding.Add("gzip");
        var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = content };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return fixture.CreateClient().SendAsync(request);
    }

    private static string Nanos(DateTimeOffset t) => ((t.ToUnixTimeMilliseconds()) * 1_000_000).ToString(System.Globalization.CultureInfo.InvariantCulture);

    private static string Otlp(params (DateTimeOffset At, string Body)[] records) => JsonSerializer.Serialize(new
    {
        resourceLogs = new[]
        {
            new
            {
                resource = new { attributes = new[] { new { key = "service.name", value = new { stringValue = "billing" } } } },
                scopeLogs = new[]
                {
                    new { logRecords = records.Select(r => new { timeUnixNano = Nanos(r.At), severityText = "ERROR", body = new { stringValue = r.Body } }).ToArray() }
                }
            }
        }
    });

    [Fact]
    public async Task A_gzipped_otlp_export_from_the_collector_is_stored()
    {
        var (id, token) = await SetupAsync();
        var r = await PostAsync($"/api/v1/projects/{id}/otlp/v1/logs", token, Otlp((DateTimeOffset.UtcNow, "gzip works (test data)")), gzip: true);
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        await using var db = fixture.CreateDbContext();
        Assert.True(await db.LogRecords.AnyAsync(l => l.ProjectId == id && l.Message == "gzip works (test data)"));
    }

    [Fact]
    public async Task A_gzipped_json_batch_is_stored()
    {
        var (id, token) = await SetupAsync();
        var body = JsonSerializer.Serialize(new
        {
            source = "app.jsonl",
            records = new[] { new { timestamp = DateTimeOffset.UtcNow, level = "error", service = "billing", message = "json gzip (test data)" } }
        });
        var r = await PostAsync($"/api/v1/projects/{id}/logs", token, body, gzip: true);
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
    }

    [Fact]
    public async Task A_small_compressed_body_that_expands_past_the_limit_is_refused()
    {
        var (id, token) = await SetupAsync();
        // About 20 MB of text compresses to a few kilobytes; the OTLP endpoint accepts 8 MB.
        var huge = Otlp((DateTimeOffset.UtcNow, new string('a', 20 * 1024 * 1024)));
        var r = await PostAsync($"/api/v1/projects/{id}/otlp/v1/logs", token, huge, gzip: true);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, r.StatusCode);
    }

    [Fact]
    public async Task A_json_message_longer_than_8000_characters_is_cut_instead_of_refusing_the_batch()
    {
        var (id, token) = await SetupAsync();
        var trace = "System.InvalidOperationException: boom (test data)\n" + string.Concat(Enumerable.Repeat("   at Shop.Checkout.Run()\n", 1000));
        var body = JsonSerializer.Serialize(new
        {
            source = "app.jsonl",
            records = new[]
            {
                new { timestamp = DateTimeOffset.UtcNow, level = "error", service = "billing", message = trace },
                new { timestamp = DateTimeOffset.UtcNow, level = "info", service = "billing", message = "short line (test data)" }
            }
        });
        var r = await PostAsync($"/api/v1/projects/{id}/logs", token, body, gzip: false);
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        await using var db = fixture.CreateDbContext();
        var lengths = await db.LogRecords.Where(l => l.ProjectId == id).Select(l => l.Message.Length).ToListAsync();
        Assert.Equal(2, lengths.Count);
        Assert.Contains(8000, lengths);
    }

    [Fact]
    public async Task An_otlp_record_with_an_impossible_timestamp_is_rejected_alone_with_a_partial_success()
    {
        var (id, token) = await SetupAsync();
        var r = await PostAsync($"/api/v1/projects/{id}/otlp/v1/logs", token,
            Otlp((DateTimeOffset.UtcNow, "kept (test data)"), (DateTimeOffset.UtcNow.AddDays(30), "from the future (test data)")), gzip: false);
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        var body = await r.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(1, body.GetProperty("partialSuccess").GetProperty("rejectedLogRecords").GetInt32());
        await using var db = fixture.CreateDbContext();
        var messages = await db.LogRecords.Where(l => l.ProjectId == id).Select(l => l.Message).ToListAsync();
        Assert.Equal(["kept (test data)"], messages);
    }
}
