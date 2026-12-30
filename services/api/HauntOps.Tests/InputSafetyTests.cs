using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using HauntOps.Api.Ingestion;
using Microsoft.EntityFrameworkCore;

namespace HauntOps.Tests;

/// <summary>
/// Input that PostgreSQL cannot store, and bodies over an endpoint's limit, are client errors, never server errors.
/// Found by the end-to-end security probe: a NUL character (U+0000) in any text field gave 500.
/// </summary>
[Collection("postgres")]
public class InputSafetyTests(PostgresFixture fixture)
{
    private static async Task<Guid> ProjectAsync(HttpClient client)
    {
        var r = await client.PostAsJsonAsync("/api/v1/projects", new { name = "Input safety project (test data)" });
        return (await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private static StringContent Json(string raw) => new(raw, Encoding.UTF8, "application/json");

    [Fact]
    public async Task A_nul_character_in_a_json_body_is_a_validation_error()
    {
        var (owner, _) = await fixture.CreateSignedInClientAsync();
        var projectId = await ProjectAsync(owner);

        var incident = await owner.PostAsync("/api/v1/incidents",
            Json($$"""{"projectId":"{{projectId}}","title":"a\u0000b","description":"d","severity":"Low"}"""));
        Assert.Equal(HttpStatusCode.BadRequest, incident.StatusCode);
        Assert.Contains("NUL", await incident.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PostAsync("/api/v1/projects", Json("""{"name":"x\u0000"}"""))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await fixture.CreateClient().PostAsync("/api/v1/auth/login",
            Json("""{"email":"a\u0000@test.invalid","password":"long-enough-password"}"""))).StatusCode);

        await using var db = fixture.CreateDbContext();
        Assert.Equal(0, await db.Incidents.CountAsync(i => i.ProjectId == projectId));
    }

    [Fact]
    public async Task An_escaped_backslash_before_u0000_is_ordinary_text()
    {
        var (owner, _) = await fixture.CreateSignedInClientAsync();
        var projectId = await ProjectAsync(owner);
        // JSON "\\u0000" is a backslash followed by the letters u0000, not a NUL character.
        var r = await owner.PostAsync("/api/v1/incidents",
            Json($$"""{"projectId":"{{projectId}}","title":"path C:\\u0000 (test data)","description":"d","severity":"Low"}"""));
        Assert.Equal(HttpStatusCode.Created, r.StatusCode);
    }

    [Fact]
    public async Task A_nul_character_in_the_query_string_is_a_validation_error()
    {
        var (owner, _) = await fixture.CreateSignedInClientAsync();
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.GetAsync("/api/v1/search?q=ab%00cd")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await owner.GetAsync("/api/v1/search?q=abcd")).StatusCode);
    }

    [Fact]
    public async Task Token_and_webhook_endpoints_refuse_nul_characters_too()
    {
        var (owner, _) = await fixture.CreateSignedInClientAsync();
        var projectId = await ProjectAsync(owner);
        var token = (await (await owner.PostAsJsonAsync($"/api/v1/projects/{projectId}/tokens", new { name = "collector" }))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("value").GetString()!;
        var collector = fixture.CreateClient();
        collector.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var logs = await collector.PostAsync($"/api/v1/projects/{projectId}/logs", Json(
            """{"source":"t","records":[{"timestamp":"2026-12-01T00:00:00Z","level":"error","service":"s","message":"m\u0000"}]}"""));
        Assert.Equal(HttpStatusCode.BadRequest, logs.StatusCode);

        var alert = await SignedAlertAsync(owner, projectId, """{"title":"a\u0000b","severity":"Low"}""");
        Assert.Equal(HttpStatusCode.BadRequest, alert.StatusCode);

        await using var db = fixture.CreateDbContext();
        Assert.Equal(0, await db.LogRecords.CountAsync(l => l.ProjectId == projectId));
        Assert.Equal(0, await db.Incidents.CountAsync(i => i.ProjectId == projectId));
    }

    [Fact]
    public async Task Line_breaks_and_control_characters_in_an_incident_title_become_spaces()
    {
        var (owner, _) = await fixture.CreateSignedInClientAsync();
        var projectId = await ProjectAsync(owner);
        var created = await owner.PostAsJsonAsync("/api/v1/incidents", new { projectId, title = "one\r\ntwo\u001b[31m\u2028x", description = "a\nb", severity = "Low" });
        var incident = await created.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("one  two [31m x", incident.GetProperty("title").GetString());
        Assert.Equal("a\nb", incident.GetProperty("description").GetString()); // descriptions keep their lines

        var path = $"/api/v1/incidents/{incident.GetProperty("id").GetGuid()}";
        var edited = await (await owner.PatchAsJsonAsync(path, new { title = "three\nfour" })).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("three four", edited.GetProperty("title").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, (await owner.PatchAsJsonAsync(path, new { title = "\u0001\u0002" })).StatusCode);

        var signed = await SignedAlertAsync(owner, projectId, """{"title":"five\nsix","severity":"Low"}""");
        Assert.Equal(HttpStatusCode.Created, signed.StatusCode);
        await using var db = fixture.CreateDbContext();
        Assert.True(await db.Incidents.AnyAsync(i => i.ProjectId == projectId && i.Title == "five six"));

        var labels = new Dictionary<string, string>();
        var alert = new SenderAlert(true, "f", "", null, labels, new Dictionary<string, string> { ["summary"] = "seven\neight" });
        Assert.Equal("seven eight", AlertPayload.Title(alert));
    }

    [Theory]
    [InlineData("invoice\u202Egnp.exe", "invoice gnp.exe")] // right-to-left override
    [InlineData("a\u202Ab\u202Bc\u202Cd\u202De", "a b c d e")]
    [InlineData("a\u2066b\u2067c\u2068d\u2069e", "a b c d e")]
    [InlineData("\u202E\u2069", "")]
    [InlineData("\U0001F469\u200D\U0001F4BB on call", "\U0001F469\u200D\U0001F4BB on call")] // an emoji made of two, joined
    [InlineData("\u0645\u06CC\u200C\u062E\u0648\u0627\u0647\u0645\u200F", "\u0645\u06CC\u200C\u062E\u0648\u0627\u0647\u0645\u200F")] // Persian, with a non-joiner
    public void A_title_loses_text_direction_overrides_but_keeps_joiners(string title, string expected) =>
        Assert.Equal(expected, HauntOps.Api.Incidents.IncidentTitle.Clean(title));

    private async Task<HttpResponseMessage> SignedAlertAsync(HttpClient owner, Guid projectId, string body)
    {
        var secret = (await (await owner.PostAsync($"/api/v1/projects/{projectId}/webhook-secret", null))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("value").GetString()!;
        var ts = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString();
        var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/webhooks/alerts/{projectId}") { Content = Json(body) };
        request.Headers.Add("X-HauntOps-Timestamp", ts);
        request.Headers.Add("X-HauntOps-Signature", AlertWebhookEndpoints.Sign(secret, ts, Encoding.UTF8.GetBytes(body)));
        return await fixture.CreateClient().SendAsync(request);
    }

    [Theory]
    [InlineData("/alertmanager")]
    [InlineData("")]
    public async Task A_body_over_the_alert_limit_is_413_not_a_server_error(string suffix)
    {
        var (owner, _) = await fixture.CreateSignedInClientAsync();
        var projectId = await ProjectAsync(owner);
        var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/webhooks/alerts/{projectId}{suffix}")
        {
            Content = new ByteArrayContent(new byte[AlertWebhookEndpoints.MaxBodyBytes + 1024])
        };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "hopa_x");
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, (await fixture.CreateClient().SendAsync(request)).StatusCode);
    }
}
