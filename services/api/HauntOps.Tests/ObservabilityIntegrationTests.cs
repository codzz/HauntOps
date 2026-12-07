using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace HauntOps.Tests;

/// <summary>Saving and testing Prometheus, Grafana Loki, Elastic and Azure Monitor. Test data only; the providers are faked.</summary>
[Collection("postgres")]
public class ObservabilityIntegrationTests(PostgresFixture fixture)
{
    // An IP literal on a public address passes the outbound guard without a DNS lookup.
    private const string Server = "https://8.8.8.8:3100";
    private const string Tenant = "11111111-1111-1111-1111-111111111111";
    private const string ClientId = "22222222-2222-2222-2222-222222222222";
    private const string Workspace = "33333333-3333-3333-3333-333333333333";

    private static async Task<Guid> ProjectAsync(HttpClient client)
    {
        var r = await client.PostAsJsonAsync("/api/v1/projects", new { name = "Observability" });
        Assert.Equal(HttpStatusCode.Created, r.StatusCode);
        return (await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static Task<HttpResponseMessage> SaveAsync(HttpClient client, Guid projectId, string kind, object body) =>
        client.PutAsJsonAsync($"/api/v1/projects/{projectId}/integrations/{kind}", body);

    private static async Task<JsonElement> TestAsync(HttpClient client, Guid projectId, string kind)
    {
        var response = await client.PostAsync($"/api/v1/projects/{projectId}/integrations/{kind}/test", null);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static async Task<string> ErrorsAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        return await response.Content.ReadAsStringAsync();
    }

    [Fact]
    public async Task Loki_saves_without_a_credential_when_auth_is_none_and_tests_its_labels_endpoint()
    {
        var (client, _) = await fixture.CreateSignedInClientAsync();
        var projectId = await ProjectAsync(client);
        var saved = await SaveAsync(client, projectId, "loki", new { settings = new { baseUrl = Server + "/", auth = "none" } });
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var config = (await saved.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("config");
        Assert.Equal(Server, config.GetProperty("baseUrl").GetString());
        Assert.Equal("{service_name=~\"{services}\"}", config.GetProperty("query").GetString());
        Assert.Equal("service_name", config.GetProperty("serviceLabel").GetString());

        fixture.Http.Respond(_ => Json("""{"status":"success","data":["service_name","level"]}"""));
        var ok = await TestAsync(client, projectId, "loki");
        Assert.Equal("Connected", ok.GetProperty("status").GetString());
        var call = Assert.Single(fixture.Http.Requests);
        Assert.Equal(Server + "/loki/api/v1/labels", call.RequestUri!.AbsoluteUri);
        Assert.Null(call.Headers.Authorization);
    }

    [Fact]
    public async Task Basic_auth_sends_user_and_password_and_needs_a_colon()
    {
        var (client, _) = await fixture.CreateSignedInClientAsync();
        var projectId = await ProjectAsync(client);
        var bad = await SaveAsync(client, projectId, "loki", new { secret = "no-colon-here", settings = new { baseUrl = Server, auth = "basic" } });
        Assert.Contains("user:password", await ErrorsAsync(bad));

        Assert.Equal(HttpStatusCode.OK, (await SaveAsync(client, projectId, "loki",
            new { secret = "12345:glc_test_not_real", settings = new { baseUrl = Server, auth = "basic" } })).StatusCode);
        fixture.Http.Respond(_ => Json("""{"status":"success","data":[]}"""));
        await TestAsync(client, projectId, "loki");
        var auth = Assert.Single(fixture.Http.Requests).Headers.Authorization!;
        Assert.Equal("Basic", auth.Scheme);
        Assert.Equal("12345:glc_test_not_real", Encoding.UTF8.GetString(Convert.FromBase64String(auth.Parameter!)));
    }

    [Fact]
    public async Task A_credential_is_required_for_bearer_and_refused_for_none()
    {
        var (client, _) = await fixture.CreateSignedInClientAsync();
        var projectId = await ProjectAsync(client);
        Assert.Contains("secret", await ErrorsAsync(await SaveAsync(client, projectId, "prometheus",
            new { settings = new { baseUrl = Server, auth = "bearer", queries = new[] { new { name = "Errors", query = "up" } } } })));
        Assert.Contains("secret", await ErrorsAsync(await SaveAsync(client, projectId, "prometheus",
            new { secret = "token", settings = new { baseUrl = Server, auth = "none", queries = new[] { new { name = "Errors", query = "up" } } } })));
    }

    [Fact]
    public async Task Switching_to_no_authentication_deletes_the_stored_credential()
    {
        var (client, _) = await fixture.CreateSignedInClientAsync();
        var projectId = await ProjectAsync(client);
        await SaveAsync(client, projectId, "loki", new { secret = "token_test_not_real", settings = new { baseUrl = Server, auth = "bearer" } });
        var saved = await SaveAsync(client, projectId, "loki", new { settings = new { baseUrl = Server, auth = "none" } });
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        Assert.Equal(JsonValueKind.Null, (await saved.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("secretHint").ValueKind);
        await using var db = fixture.CreateDbContext();
        Assert.Null(await db.Integrations.Where(i => i.ProjectId == projectId).Select(i => i.SecretCiphertext).SingleAsync());
    }

    [Fact]
    public async Task A_stored_credential_is_never_sent_to_a_changed_server_address()
    {
        var (client, _) = await fixture.CreateSignedInClientAsync();
        var projectId = await ProjectAsync(client);
        Assert.Equal(HttpStatusCode.OK, (await SaveAsync(client, projectId, "elastic",
            new { secret = "ZWxhc3RpYzp0ZXN0", settings = new { baseUrl = Server, auth = "apiKey" } })).StatusCode);

        // Same server, other settings: the stored key is kept.
        Assert.Equal(HttpStatusCode.OK, (await SaveAsync(client, projectId, "elastic",
            new { settings = new { baseUrl = Server + "/", auth = "apiKey", index = "app-*" } })).StatusCode);
        // Another server without the key again: refused, and nothing is sent anywhere.
        fixture.Http.Respond(_ => Json("""{"count":1}"""));
        var moved = await SaveAsync(client, projectId, "elastic", new { settings = new { baseUrl = "https://8.8.4.4:9200", auth = "apiKey" } });
        Assert.Contains("server address changed", await ErrorsAsync(moved));
        Assert.Empty(fixture.Http.Requests);
        // With the key entered again it is accepted.
        Assert.Equal(HttpStatusCode.OK, (await SaveAsync(client, projectId, "elastic",
            new { secret = "bmV3OmtleQ", settings = new { baseUrl = "https://8.8.4.4:9200", auth = "apiKey" } })).StatusCode);
    }

    [Fact]
    public async Task Prometheus_needs_one_to_ten_named_queries_and_tests_buildinfo_with_a_bearer_token()
    {
        var (client, _) = await fixture.CreateSignedInClientAsync();
        var projectId = await ProjectAsync(client);
        Assert.Contains("queries", await ErrorsAsync(await SaveAsync(client, projectId, "prometheus",
            new { settings = new { baseUrl = Server, auth = "none", queries = Array.Empty<object>() } })));
        var eleven = Enumerable.Range(1, 11).Select(i => new { name = $"q{i}", query = "up" }).ToArray();
        Assert.Contains("queries", await ErrorsAsync(await SaveAsync(client, projectId, "prometheus",
            new { settings = new { baseUrl = Server, auth = "none", queries = eleven } })));

        var saved = await SaveAsync(client, projectId, "prometheus", new
        {
            secret = "prom_test_not_real",
            settings = new { baseUrl = Server, auth = "bearer", queries = new[] { new { name = "5xx rate", query = "sum(rate(http_requests_total{service=~\"{services}\",code=~\"5..\"}[5m]))" } } }
        });
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        fixture.Http.Respond(_ => Json("""{"status":"success","data":{"version":"2.53.0"}}"""));
        var ok = await TestAsync(client, projectId, "prometheus");
        Assert.Equal("Connected", ok.GetProperty("status").GetString());
        Assert.Contains("2.53.0", ok.GetProperty("lastCheckResult").GetString());
        var call = Assert.Single(fixture.Http.Requests);
        Assert.Equal(Server + "/api/v1/status/buildinfo", call.RequestUri!.AbsoluteUri);
        Assert.Equal("Bearer prom_test_not_real", call.Headers.Authorization!.ToString());
    }

    [Fact]
    public async Task Elastic_uses_ecs_defaults_sends_an_api_key_and_reports_a_missing_index()
    {
        var (client, _) = await fixture.CreateSignedInClientAsync();
        var projectId = await ProjectAsync(client);
        var saved = await SaveAsync(client, projectId, "elastic", new { secret = "ZWxhc3RpYzp0ZXN0", settings = new { baseUrl = Server, auth = "apiKey", index = "app-logs" } });
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var fields = (await saved.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("config").GetProperty("fields");
        Assert.Equal("@timestamp", fields.GetProperty("timestamp").GetString());
        Assert.Equal("service.name", fields.GetProperty("service").GetString());

        fixture.Http.Respond(_ => Json("""{"error":{"type":"index_not_found_exception"},"status":404}""", HttpStatusCode.NotFound));
        var failed = await TestAsync(client, projectId, "elastic");
        Assert.Equal("Failed", failed.GetProperty("status").GetString());
        Assert.Contains("app-logs", failed.GetProperty("lastCheckResult").GetString());
        var call = Assert.Single(fixture.Http.Requests);
        Assert.Equal(Server + "/app-logs/_count", call.RequestUri!.AbsoluteUri);
        Assert.Equal("ApiKey ZWxhc3RpYzp0ZXN0", call.Headers.Authorization!.ToString());

        fixture.Http.Respond(_ => Json("""{"count":1234}"""));
        var ok = await TestAsync(client, projectId, "elastic");
        Assert.Equal("Connected", ok.GetProperty("status").GetString());
        Assert.Contains("1234", ok.GetProperty("lastCheckResult").GetString());
    }

    [Fact]
    public async Task An_api_key_is_only_for_elastic_and_field_names_are_checked()
    {
        var (client, _) = await fixture.CreateSignedInClientAsync();
        var projectId = await ProjectAsync(client);
        Assert.Contains("auth", await ErrorsAsync(await SaveAsync(client, projectId, "loki", new { secret = "k", settings = new { baseUrl = Server, auth = "apiKey" } })));
        Assert.Contains("fields", await ErrorsAsync(await SaveAsync(client, projectId, "elastic",
            new { settings = new { baseUrl = Server, auth = "none", fields = new { message = "msg\"}" } } })));
        Assert.Contains("index", await ErrorsAsync(await SaveAsync(client, projectId, "elastic",
            new { settings = new { baseUrl = Server, auth = "none", index = "../_cluster" } })));
    }

    [Theory]
    [InlineData("loki")]
    [InlineData("elastic")]
    public async Task A_private_or_plain_http_server_is_refused_on_save(string kind)
    {
        var (client, _) = await fixture.CreateSignedInClientAsync();
        var projectId = await ProjectAsync(client);
        Assert.Contains("HAUNTOPS_ALLOW_PRIVATE_HOSTS", await ErrorsAsync(await SaveAsync(client, projectId, kind,
            new { settings = new { baseUrl = "https://10.0.0.5:3100", auth = "none" } })));
        Assert.Contains("https", await ErrorsAsync(await SaveAsync(client, projectId, kind,
            new { settings = new { baseUrl = "http://8.8.8.8:3100", auth = "none" } })));
    }

    [Fact]
    public async Task A_sign_in_page_instead_of_the_api_is_reported_not_thrown()
    {
        var (client, _) = await fixture.CreateSignedInClientAsync();
        var projectId = await ProjectAsync(client);
        await SaveAsync(client, projectId, "prometheus", new { settings = new { baseUrl = Server, auth = "none", queries = new[] { new { name = "Up", query = "up" } } } });
        fixture.Http.Respond(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<html>Sign in</html>", Encoding.UTF8, "text/html") });
        var failed = await TestAsync(client, projectId, "prometheus");
        Assert.Equal("Failed", failed.GetProperty("status").GetString());
        Assert.Contains("not the Prometheus API", failed.GetProperty("lastCheckResult").GetString());
    }

    [Fact]
    public async Task Azure_monitor_needs_tenant_client_workspace_and_secret()
    {
        var (client, _) = await fixture.CreateSignedInClientAsync();
        var projectId = await ProjectAsync(client);
        var errors = await ErrorsAsync(await SaveAsync(client, projectId, "azuremonitor", new { settings = new { tenantId = "nope" } }));
        Assert.Contains("secret", errors);
        Assert.Contains("tenantId", errors);
        Assert.Contains("clientId", errors);
        Assert.Contains("workspaceId", errors);
    }

    [Fact]
    public async Task Azure_monitor_signs_in_with_the_client_secret_then_runs_a_query()
    {
        var (client, _) = await fixture.CreateSignedInClientAsync();
        var projectId = await ProjectAsync(client);
        var saved = await SaveAsync(client, projectId, "azuremonitor",
            new { secret = "client~secret~test~not~real", settings = new { tenantId = Tenant, clientId = ClientId, workspaceId = Workspace } });
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        Assert.Contains("AppTraces", (await saved.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("config").GetProperty("query").GetString());

        fixture.Http.Respond(r => r.RequestUri!.Host == "login.microsoftonline.com"
            ? Json("""{"access_token":"eyJ.test.token","expires_in":3600}""")
            : Json("""{"tables":[{"name":"PrimaryResult","columns":[{"name":"print_0"}],"rows":[[1]]}]}"""));
        var ok = await TestAsync(client, projectId, "azuremonitor");
        Assert.Equal("Connected", ok.GetProperty("status").GetString());
        Assert.Equal(2, fixture.Http.Requests.Count);
        Assert.Equal($"https://login.microsoftonline.com/{Tenant}/oauth2/v2.0/token", fixture.Http.Requests[0].RequestUri!.AbsoluteUri);
        Assert.Contains("client_secret=client~secret~test~not~real", fixture.Http.Bodies[0]);
        Assert.Contains("scope=https%3A%2F%2Fapi.loganalytics.io%2F.default", fixture.Http.Bodies[0]);
        Assert.StartsWith($"https://api.loganalytics.io/v1/workspaces/{Workspace}/query", fixture.Http.Requests[1].RequestUri!.AbsoluteUri);
        Assert.Equal("Bearer eyJ.test.token", fixture.Http.Requests[1].Headers.Authorization!.ToString());

        fixture.Http.Respond(_ => Json("""{"error":"invalid_client"}""", HttpStatusCode.Unauthorized));
        var failed = await TestAsync(client, projectId, "azuremonitor");
        Assert.Contains("refused the client id or secret", failed.GetProperty("lastCheckResult").GetString());
        Assert.DoesNotContain("client~secret", failed.GetProperty("lastCheckResult").GetString());
    }
}
