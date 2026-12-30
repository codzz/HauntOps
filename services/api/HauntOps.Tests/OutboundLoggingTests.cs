using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HauntOps.Api.Integrations;
using HauntOps.Api.Models;
using HauntOps.Api.Notifications;
using HauntOps.Domain;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace HauntOps.Tests;

/// <summary>
/// A Slack webhook's secret is in its URL, so no log line may hold the address of an outbound request, whatever the log
/// level. The API runs with every log line on, and its own client registration; only the network is faked.
/// </summary>
[Collection("postgres")]
public class OutboundLoggingTests(PostgresFixture fixture)
{
    private const string SecretPart = "notarealwebhook0logging"; // test value only
    private const string SlackWebhook = $"https://hooks.slack.com/services/TESTONLY/TESTONLY/{SecretPart}";

    private readonly RecordingLoggerProvider _logs = new();
    private readonly FakeHttpHandler _slack = new();

    private WebApplicationFactory<Program> VerboseApi() => fixture.WithWebHostBuilder(b => b.ConfigureTestServices(s =>
    {
        s.RemoveAll<ILoggerProvider>(); // not the console or the Windows event log at this level
        s.AddSingleton<ILoggerProvider>(_logs);
        s.PostConfigure<LoggerFilterOptions>(o =>
        {
            o.MinLevel = LogLevel.Trace;
            o.Rules.Clear();
        });
        s.AddHttpClient(ConnectionTester.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => _slack);
        s.AddHttpClient(ModelConnectionTester.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => _slack);
    }));

    private void AssertNoWebhookLogged()
    {
        Assert.Contains(_logs.Lines, l => l.StartsWith("Trace", StringComparison.Ordinal) || l.StartsWith("Debug", StringComparison.Ordinal));
        Assert.DoesNotContain(_logs.Lines, l => l.Contains(SecretPart, StringComparison.Ordinal) || l.Contains("/services/TESTONLY", StringComparison.Ordinal));
    }

    private async Task<(HttpClient Owner, Guid ProjectId, Guid IncidentId)> SlackProjectAsync()
    {
        var (owner, _) = await fixture.CreateSignedInClientAsync(origin: DataOrigin.Live);
        var project = await Json(await owner.PostAsJsonAsync("/api/v1/projects", new { name = "Outbound logging (test)" }));
        var projectId = project.GetProperty("id").GetGuid();
        await Json(await owner.PutAsJsonAsync($"/api/v1/projects/{projectId}/integrations/slack", new { secret = SlackWebhook, channelLabel = "#test" }));
        var incident = await Json(await owner.PostAsJsonAsync("/api/v1/incidents", new { projectId, title = "Test", description = "test", severity = "Low" }));
        return (owner, projectId, incident.GetProperty("id").GetGuid());
    }

    private static async Task<JsonElement> Json(HttpResponseMessage r)
    {
        Assert.True(r.IsSuccessStatusCode, $"{(int)r.StatusCode}: {await r.Content.ReadAsStringAsync()}");
        return await r.Content.ReadFromJsonAsync<JsonElement>();
    }

    [Theory]
    [InlineData(ConnectionTester.HttpClientName)]
    [InlineData(ModelConnectionTester.HttpClientName)]
    public async Task A_named_client_never_logs_the_address_it_calls(string name)
    {
        await using var api = VerboseApi();
        _slack.Respond(_ => new HttpResponseMessage(HttpStatusCode.OK));
        using var response = await api.Services.GetRequiredService<IHttpClientFactory>().CreateClient(name).GetAsync(SlackWebhook);
        Assert.Single(_slack.Requests);
        AssertNoWebhookLogged();
    }

    [Theory]
    [InlineData(HttpStatusCode.OK)]
    [InlineData(HttpStatusCode.NotFound)]
    public async Task An_approved_slack_action_never_logs_the_webhook_and_a_refusal_is_logged(HttpStatusCode status)
    {
        var (owner, _, incidentId) = await SlackProjectAsync();
        var approval = await Json(await owner.PostAsJsonAsync($"/api/v1/incidents/{incidentId}/approvals", new { actionType = "slack.notify" }));
        await using var api = VerboseApi();
        _slack.Respond(_ => new HttpResponseMessage(status) { Content = new StringContent("remote text") });
        var id = approval.GetProperty("id").GetGuid();
        var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/approvals/{id}/approve") { Content = JsonContent.Create(new { version = 1 }) };
        request.Headers.Add("Cookie", fixture.SessionCookieFor(owner));
        await Json(await api.CreateClient().SendAsync(request));

        Assert.Equal(SlackWebhook, Assert.Single(_slack.Requests).RequestUri!.ToString());
        AssertNoWebhookLogged();
        var failures = _logs.Lines.Where(l => l.StartsWith("Warning", StringComparison.Ordinal) && l.Contains(id.ToString(), StringComparison.Ordinal)).ToList();
        if (status == HttpStatusCode.OK) Assert.Empty(failures);
        else Assert.Contains("HTTP 404", Assert.Single(failures));
        Assert.DoesNotContain(failures, l => l.Contains("remote text", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(HttpStatusCode.OK)]
    [InlineData(HttpStatusCode.NotFound)]
    public async Task A_slack_notification_never_logs_the_webhook_and_a_refusal_is_logged(HttpStatusCode status)
    {
        var (_, projectId, _) = await SlackProjectAsync();
        await using var api = VerboseApi();
        _slack.Respond(_ => new HttpResponseMessage(status));
        fixture.Http.Respond(_ => new HttpResponseMessage(status));
        var dispatcher = api.Services.GetRequiredService<NotificationDispatcher>();
        // The fixture's own API delivers from the same table, so add deliveries until this one has sent one.
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (_slack.Requests.Count == 0 && DateTime.UtcNow < deadline)
        {
            await using (var db = fixture.CreateDbContext())
            {
                db.NotificationDeliveries.Add(new NotificationDelivery
                {
                    Id = Guid.NewGuid(), Channel = "slack", ProjectId = projectId, Subject = "test", Text = "test", CreatedAt = DateTimeOffset.UtcNow
                });
                await db.SaveChangesAsync();
            }
            await dispatcher.DeliverOnceAsync(CancellationToken.None);
        }

        Assert.Equal(SlackWebhook, _slack.Requests[0].RequestUri!.ToString());
        AssertNoWebhookLogged();
        if (status != HttpStatusCode.OK) Assert.Contains(_logs.Lines, l => l.Contains("Slack answered HTTP 404", StringComparison.Ordinal));
    }
}
