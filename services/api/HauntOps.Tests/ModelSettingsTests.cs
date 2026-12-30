using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using HauntOps.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace HauntOps.Tests;

/// <summary>
/// Model provider settings in the UI (administrators only). The settings are one row for the whole installation, so
/// every test removes it again; the collection runs these tests one at a time with the others.
/// </summary>
[Collection("postgres")]
public class ModelSettingsTests(PostgresFixture fixture)
{
    // Test values only.
    private const string AnthropicKey = "sk-ant-test-key-0000000000000000000000ABCD";
    private const string OpenAiKey = "sk-test-openai-key-000000000000000000WXYZ";

    private async Task<HttpClient> AdminAsync() => (await fixture.CreateSignedInClientAsync(isAdmin: true)).Client;

    private async Task ResetAsync()
    {
        await using var db = fixture.CreateDbContext();
        await db.ModelSettings.ExecuteDeleteAsync();
    }

    private static async Task<JsonElement> Ok(HttpResponseMessage r)
    {
        Assert.True(r.IsSuccessStatusCode, $"{(int)r.StatusCode}: {await r.Content.ReadAsStringAsync()}");
        return await r.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static string OpenAiReply(string content) =>
        JsonSerializer.Serialize(new { choices = new[] { new { message = new { role = "assistant", content } } } });

    [Theory]
    [InlineData("us-east-1", true)]
    [InlineData("us-gov-west-1", true)]
    [InlineData("europe-west4", true)]
    [InlineData("northamerica-northeast1", true)]
    [InlineData("", false)]
    [InlineData("us", false)]
    [InlineData("u-east-1", false)]
    [InlineData("US-EAST-1", false)]
    [InlineData("us-east-", false)]
    [InlineData("us--east", false)]
    [InlineData("us-east-1\n", false)]
    [InlineData("us-east-1.example.com", false)]
    [InlineData("us-east-1/path", false)]
    [InlineData("https://us-east-1", false)]
    public void A_region_code_is_told_apart_from_an_address(string value, bool expected) =>
        Assert.Equal(expected, ModelRequests.IsRegion(value));

    [Fact]
    public void A_region_code_has_a_length_limit_and_long_input_is_refused_quickly()
    {
        Assert.True(ModelRequests.IsRegion("us-" + new string('a', 60)));
        Assert.False(ModelRequests.IsRegion("us-" + new string('a', 61)));
        Assert.False(ModelRequests.IsRegion("us" + string.Concat(Enumerable.Repeat("-a", 500_000)) + "!"));
    }

    [Fact]
    public async Task Only_administrators_can_read_or_change_model_settings()
    {
        var (user, _) = await fixture.CreateSignedInClientAsync();
        Assert.Equal(HttpStatusCode.Forbidden, (await user.GetAsync("/api/v1/admin/model")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await user.PutAsJsonAsync("/api/v1/admin/model", new { mode = "live" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await user.PostAsync("/api/v1/admin/model/test", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await user.DeleteAsync("/api/v1/admin/model")).StatusCode);
    }

    [Fact]
    public async Task Without_stored_settings_the_environment_applies()
    {
        await ResetAsync();
        var admin = await AdminAsync();
        var body = await Ok(await admin.GetAsync("/api/v1/admin/model"));
        Assert.Equal("environment", body.GetProperty("source").GetString());
        Assert.Equal("replay", body.GetProperty("mode").GetString());
    }

    [Fact]
    public async Task Saving_an_anthropic_model_stores_the_key_encrypted_and_switches_the_installation_to_live()
    {
        await ResetAsync();
        var admin = await AdminAsync();
        try
        {
            var missingKey = await admin.PutAsJsonAsync("/api/v1/admin/model", new { mode = "live", provider = "anthropic", model = "anthropic-model-name" });
            Assert.Equal(HttpStatusCode.BadRequest, missingKey.StatusCode);
            Assert.Contains("apiKey", await missingKey.Content.ReadAsStringAsync());

            var saved = await admin.PutAsJsonAsync("/api/v1/admin/model",
                new { mode = "live", provider = "anthropic", model = "anthropic-model-name", apiKey = AnthropicKey });
            var text = await saved.Content.ReadAsStringAsync();
            Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
            Assert.DoesNotContain(AnthropicKey, text);
            var body = JsonDocument.Parse(text).RootElement;
            Assert.Equal("database", body.GetProperty("source").GetString());
            Assert.True(body.GetProperty("keyConfigured").GetBoolean());
            Assert.Equal("••••ABCD", body.GetProperty("keyHint").GetString());
            Assert.Equal("NotTested", body.GetProperty("status").GetString());

            Assert.Equal("live", (await Ok(await fixture.CreateClient().GetAsync("/api/v1/config"))).GetProperty("modelMode").GetString());
            await using var db = fixture.CreateDbContext();
            var row = await db.ModelSettings.SingleAsync();
            Assert.DoesNotContain(AnthropicKey, row.SecretCiphertext);
            var audit = await db.AuditEvents.Where(a => a.Action == "model_settings.updated").OrderByDescending(a => a.Id).FirstAsync();
            Assert.DoesNotContain(AnthropicKey, audit.Details);
        }
        finally { await ResetAsync(); }
    }

    [Fact]
    public async Task A_local_openai_compatible_server_needs_no_key_but_openai_itself_does()
    {
        await ResetAsync();
        var admin = await AdminAsync();
        try
        {
            var noKeyOpenAi = await admin.PutAsJsonAsync("/api/v1/admin/model", new { mode = "live", provider = "openai-compatible", model = "gpt-5.1" });
            Assert.Equal(HttpStatusCode.BadRequest, noKeyOpenAi.StatusCode);
            await Ok(await admin.PutAsJsonAsync("/api/v1/admin/model",
                new { mode = "live", provider = "openai-compatible", model = "llama3.1:8b", endpoint = "http://host.docker.internal:11434/v1/" }));
            var body = await Ok(await admin.GetAsync("/api/v1/admin/model"));
            Assert.False(body.GetProperty("keyConfigured").GetBoolean());
            Assert.Equal("http://host.docker.internal:11434/v1", body.GetProperty("endpoint").GetString());
        }
        finally { await ResetAsync(); }
    }

    // Where a stored key may go after an edit without a new key: only to the server it was entered for.
    public static readonly TheoryData<string, string, string, string, bool> EndpointChanges = new()
    {
        { "openai-compatible", "https://generativelanguage.googleapis.com/v1beta/openai", "openai-compatible", "https://openrouter.ai/api/v1", false },
        { "openai-compatible", "", "openai-compatible", "https://openrouter.ai/api/v1", false },
        { "openai-compatible", "https://models.example.test/v1", "openai-compatible", "https://models.example.test.evil.test/v1", false },
        { "openai-compatible", "https://models.example.test/v1", "openai-compatible", "https://models.example.test:8443/v1", false },
        { "openai-compatible", "https://models.example.test/v1", "openai-compatible", "http://models.example.test/v1", false },
        { "openai-compatible", "https://models.example.test/v1", "openai-compatible", "https://Models.Example.test/v2", true },
        { "openai-compatible", "", "openai-compatible", "https://api.openai.com/v1", true },
        { "bedrock", "us-east-1", "bedrock", "eu-west-1", true },
        { "bedrock", "us-east-1", "bedrock", "https://proxy.example.test", false },
        { "bedrock", "us-east-1", "bedrock", "https://bedrock-runtime.us-east-1.amazonaws.com", true },
    };

    [Theory]
    [MemberData(nameof(EndpointChanges))]
    public async Task A_stored_key_stays_only_when_the_model_stays_on_the_same_server(string from, string fromEndpoint, string to, string toEndpoint, bool kept)
    {
        await ResetAsync();
        var admin = await AdminAsync();
        try
        {
            await Ok(await admin.PutAsJsonAsync("/api/v1/admin/model",
                new { mode = "live", provider = from, model = "m", endpoint = fromEndpoint, apiKey = OpenAiKey }));
            var changed = await admin.PutAsJsonAsync("/api/v1/admin/model", new { mode = "live", provider = to, model = "m", endpoint = toEndpoint });
            // A provider that always needs a key refuses the change instead of losing the key.
            if (!kept && to == "bedrock") Assert.Equal(HttpStatusCode.BadRequest, changed.StatusCode);
            else Assert.Equal(kept, (await Ok(changed)).GetProperty("keyConfigured").GetBoolean());
        }
        finally { await ResetAsync(); }
    }

    [Fact]
    public async Task Changing_from_another_service_to_openai_asks_for_a_new_key_and_keeps_the_saved_settings()
    {
        await ResetAsync();
        var admin = await AdminAsync();
        const string gemini = "https://generativelanguage.googleapis.com/v1beta/openai";
        try
        {
            await Ok(await admin.PutAsJsonAsync("/api/v1/admin/model",
                new { mode = "live", provider = "openai-compatible", model = "gemini-2.5-flash", endpoint = gemini, apiKey = OpenAiKey }));
            // What the Settings page sends when the provider changes to OpenAI and the key field stays empty.
            var changed = await admin.PutAsJsonAsync("/api/v1/admin/model", new { mode = "live", provider = "openai-compatible", model = "gpt-5.1", endpoint = "" });
            Assert.Equal(HttpStatusCode.BadRequest, changed.StatusCode);
            Assert.Contains("apiKey", await changed.Content.ReadAsStringAsync());
            var stored = await Ok(await admin.GetAsync("/api/v1/admin/model"));
            Assert.Equal(gemini, stored.GetProperty("endpoint").GetString());
            Assert.True(stored.GetProperty("keyConfigured").GetBoolean());
        }
        finally { await ResetAsync(); }
    }

    [Fact]
    public async Task Azure_openai_needs_a_resource_url_an_api_version_and_a_key()
    {
        await ResetAsync();
        var admin = await AdminAsync();
        try
        {
            var r = await admin.PutAsJsonAsync("/api/v1/admin/model", new { mode = "live", provider = "azure-openai", model = "my-deployment" });
            Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
            var text = await r.Content.ReadAsStringAsync();
            Assert.Contains("endpoint", text);
            Assert.Contains("apiVersion", text);
            Assert.Contains("apiKey", text);
        }
        finally { await ResetAsync(); }
    }

    [Fact]
    public async Task The_test_sends_an_openai_style_request_and_reports_a_json_reply_as_connected()
    {
        await ResetAsync();
        var admin = await AdminAsync();
        try
        {
            await Ok(await admin.PutAsJsonAsync("/api/v1/admin/model", new { mode = "live", provider = "openai-compatible", model = "gpt-5.1", apiKey = OpenAiKey }));
            fixture.Http.Respond(_ => Json(OpenAiReply("{\"ok\": true}")));

            var body = await Ok(await admin.PostAsync("/api/v1/admin/model/test", null));
            Assert.Equal("Connected", body.GetProperty("status").GetString());
            var request = Assert.Single(fixture.Http.Requests);
            Assert.Equal("https://api.openai.com/v1/chat/completions", request.RequestUri!.ToString());
            Assert.Equal("Bearer", request.Headers.Authorization!.Scheme);
            var sent = JsonDocument.Parse(fixture.Http.Bodies[0]!).RootElement;
            Assert.Equal("gpt-5.1", sent.GetProperty("model").GetString());
            Assert.Equal("json_object", sent.GetProperty("response_format").GetProperty("type").GetString());
        }
        finally { await ResetAsync(); }
    }

    [Fact]
    public async Task A_model_that_refuses_max_tokens_is_tried_again_with_max_completion_tokens()
    {
        await ResetAsync();
        var admin = await AdminAsync();
        try
        {
            await Ok(await admin.PutAsJsonAsync("/api/v1/admin/model", new { mode = "live", provider = "openai-compatible", model = "o5", apiKey = OpenAiKey }));
            var calls = 0;
            fixture.Http.Respond(_ => ++calls == 1
                ? Json("{\"error\":{\"message\":\"Unsupported parameter: 'max_tokens' is not supported with this model. Use 'max_completion_tokens' instead.\"}}", HttpStatusCode.BadRequest)
                : Json(OpenAiReply("{\"ok\": true}")));

            var body = await Ok(await admin.PostAsync("/api/v1/admin/model/test", null));
            Assert.Equal("Connected", body.GetProperty("status").GetString());
            Assert.Equal(2, fixture.Http.Requests.Count);
            Assert.True(JsonDocument.Parse(fixture.Http.Bodies[1]!).RootElement.TryGetProperty("max_completion_tokens", out _));
        }
        finally { await ResetAsync(); }
    }

    [Fact]
    public async Task The_anthropic_test_uses_the_messages_api_and_accepts_json_in_a_code_fence()
    {
        await ResetAsync();
        var admin = await AdminAsync();
        try
        {
            await Ok(await admin.PutAsJsonAsync("/api/v1/admin/model", new { mode = "live", provider = "anthropic", model = "anthropic-model-name", apiKey = AnthropicKey }));
            fixture.Http.Respond(_ => Json(JsonSerializer.Serialize(new { content = new[] { new { type = "text", text = "```json\n{\"ok\": true}\n```" } } })));

            var body = await Ok(await admin.PostAsync("/api/v1/admin/model/test", null));
            Assert.Equal("Connected", body.GetProperty("status").GetString());
            var request = Assert.Single(fixture.Http.Requests);
            Assert.Equal("https://api.anthropic.com/v1/messages", request.RequestUri!.ToString());
            Assert.Equal(AnthropicKey, request.Headers.GetValues("x-api-key").Single());
            Assert.Equal("2023-06-01", request.Headers.GetValues("anthropic-version").Single());
        }
        finally { await ResetAsync(); }
    }

    [Fact]
    public async Task A_rejected_key_is_reported_without_the_key()
    {
        await ResetAsync();
        var admin = await AdminAsync();
        try
        {
            await Ok(await admin.PutAsJsonAsync("/api/v1/admin/model", new { mode = "live", provider = "openai-compatible", model = "gpt-5.1", apiKey = OpenAiKey }));
            fixture.Http.Respond(_ => Json($"{{\"error\":{{\"message\":\"Incorrect API key provided: {OpenAiKey}\"}}}}", HttpStatusCode.Unauthorized));

            var r = await admin.PostAsync("/api/v1/admin/model/test", null);
            var text = await r.Content.ReadAsStringAsync();
            var body = JsonDocument.Parse(text).RootElement;
            Assert.Equal("Failed", body.GetProperty("status").GetString());
            Assert.Contains("rejected the API key", body.GetProperty("lastCheckResult").GetString());
            Assert.DoesNotContain(OpenAiKey, text);
        }
        finally { await ResetAsync(); }
    }

    [Fact]
    public async Task Investigations_are_labelled_with_the_stored_mode_and_deleting_returns_to_the_environment()
    {
        await ResetAsync();
        var admin = await AdminAsync();
        try
        {
            await Ok(await admin.PutAsJsonAsync("/api/v1/admin/model",
                new { mode = "live", provider = "openai-compatible", model = "llama3.1:8b", endpoint = "http://localhost:11434/v1" }));
            var project = await Ok(await admin.PostAsJsonAsync("/api/v1/projects", new { name = "Model label project" }));
            var incident = await Ok(await admin.PostAsJsonAsync("/api/v1/incidents",
                new { projectId = project.GetProperty("id").GetGuid(), title = "t", description = "d", severity = "Low" }));
            var investigation = await Ok(await admin.PostAsync($"/api/v1/incidents/{incident.GetProperty("id").GetGuid()}/investigate", null));
            Assert.Equal("Live", investigation.GetProperty("modelOrigin").GetString());

            var reset = await Ok(await admin.DeleteAsync("/api/v1/admin/model"));
            Assert.Equal("environment", reset.GetProperty("source").GetString());
            Assert.Equal("replay", (await Ok(await fixture.CreateClient().GetAsync("/api/v1/config"))).GetProperty("modelMode").GetString());
        }
        finally { await ResetAsync(); }
    }
}
