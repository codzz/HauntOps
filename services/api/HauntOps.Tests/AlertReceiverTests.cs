using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using HauntOps.Domain;
using Microsoft.EntityFrameworkCore;

namespace HauntOps.Tests;

/// <summary>Native Alertmanager and Grafana receivers (docs/specs/alert-receivers).</summary>
[Collection("postgres")]
public class AlertReceiverTests(PostgresFixture fixture)
{
    // One base time per run, so the same minutesAgo means the same startsAt.
    private static readonly DateTimeOffset Base = DateTimeOffset.UtcNow;

    private static async Task<Guid> ProjectAsync(HttpClient client)
    {
        var r = await client.PostAsJsonAsync("/api/v1/projects", new { name = "Alert receiver project" });
        return (await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private static async Task<string> AlertTokenAsync(HttpClient owner, Guid projectId)
    {
        var r = await owner.PostAsync($"/api/v1/projects/{projectId}/alert-token", null);
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        return (await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("value").GetString()!;
    }

    private async Task<(HttpClient Owner, Guid ProjectId, string Token)> SetupAsync()
    {
        var (owner, _) = await fixture.CreateSignedInClientAsync();
        var projectId = await ProjectAsync(owner);
        await owner.PostAsJsonAsync($"/api/v1/projects/{projectId}/services", new { name = "billing" });
        return (owner, projectId, await AlertTokenAsync(owner, projectId));
    }

    private Task<HttpResponseMessage> Send(Guid projectId, string? token, string body, string sender = "alertmanager")
    {
        var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/webhooks/alerts/{projectId}/{sender}")
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        };
        if (token is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return fixture.CreateClient().SendAsync(request);
    }

    private static object Alert(string status = "firing", string fingerprint = "f1", int minutesAgo = 5,
        Dictionary<string, string>? labels = null, Dictionary<string, string>? annotations = null) => new
    {
        status,
        fingerprint,
        startsAt = Base.AddMinutes(-minutesAgo).ToString("O"),
        endsAt = "0001-01-01T00:00:00Z",
        generatorURL = "http://prometheus.test/graph",
        labels = labels ?? new() { ["alertname"] = "HighErrorRate", ["severity"] = "critical", ["service"] = "billing" },
        annotations = annotations ?? new() { ["summary"] = "Error rate above 5% (test data)" }
    };

    // Extra top-level fields stand in for what senders add between versions.
    private static string Payload(params object[] alerts) =>
        JsonSerializer.Serialize(new { version = "4", status = "firing", receiver = "hauntops", somethingNew = 1, alerts });

    private static async Task<JsonElement> Json(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    [Fact]
    public async Task An_alert_naming_a_service_by_its_old_name_is_linked_to_the_renamed_service()
    {
        var (owner, projectId, token) = await SetupAsync();
        var services = await owner.GetFromJsonAsync<JsonElement>($"/api/v1/projects/{projectId}/services");
        var billing = services.EnumerateArray().Single().GetProperty("id").GetGuid();
        var renamed = await (await owner.PatchAsJsonAsync($"/api/v1/projects/{projectId}/services/{billing}", new { name = "payments" }))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(["billing"], renamed.GetProperty("previousNames").EnumerateArray().Select(n => n.GetString()!).ToArray());

        await Json(await Send(projectId, token, Payload(Alert(fingerprint: "renamed"))));

        await using var db = fixture.CreateDbContext();
        var incident = await db.Incidents.SingleAsync(i => i.ProjectId == projectId);
        Assert.Equal(billing, incident.ServiceId);
    }

    [Theory]
    [InlineData("alertmanager")]
    [InlineData("grafana")]
    public async Task A_firing_alert_opens_one_incident_and_a_repeat_opens_none(string sender)
    {
        var (owner, projectId, token) = await SetupAsync();
        var body = Payload(Alert());

        var first = await Json(await Send(projectId, token, body, sender));
        Assert.Equal(1, first.GetProperty("created").GetInt32());
        var repeat = await Json(await Send(projectId, token, body, sender));
        Assert.Equal(0, repeat.GetProperty("created").GetInt32());
        Assert.Equal(1, repeat.GetProperty("duplicates").GetInt32());

        var incidentId = first.GetProperty("incidentIds")[0].GetGuid();
        var incident = await owner.GetFromJsonAsync<JsonElement>($"/api/v1/incidents/{incidentId}");
        Assert.Equal("Error rate above 5% (test data)", incident.GetProperty("title").GetString());
        Assert.Equal("Critical", incident.GetProperty("severity").GetString());
        Assert.Equal("billing", incident.GetProperty("serviceName").GetString());
        Assert.Equal($"webhook:{sender}", incident.GetProperty("source").GetString());
        Assert.Equal("Open", incident.GetProperty("status").GetString());
        Assert.Equal("Live", incident.GetProperty("origin").GetString());
        Assert.Contains("- alertname: HighErrorRate", incident.GetProperty("description").GetString());

        await using var db = fixture.CreateDbContext();
        Assert.Equal(1, await db.Incidents.CountAsync(i => i.ProjectId == projectId));
        Assert.Equal(0, await db.Investigations.CountAsync(i => i.ProjectId == projectId));
    }

    [Fact]
    public async Task The_same_alert_firing_again_later_opens_a_new_incident_and_resolved_alerts_open_none()
    {
        var (_, projectId, token) = await SetupAsync();
        await Json(await Send(projectId, token, Payload(Alert(minutesAgo: 60))));
        var later = await Json(await Send(projectId, token, Payload(
            Alert(minutesAgo: 5), Alert(status: "resolved", fingerprint: "f2"), Alert(status: "resolved", minutesAgo: 60))));
        Assert.Equal(1, later.GetProperty("created").GetInt32());
        // The resolved notice for the first firing closes that incident; the one for an unknown alert is ignored.
        Assert.Equal(1, later.GetProperty("resolved").GetInt32());
        Assert.Equal(1, later.GetProperty("ignored").GetInt32());

        await using var db = fixture.CreateDbContext();
        var incidents = await db.Incidents.Where(i => i.ProjectId == projectId).ToListAsync();
        Assert.Equal(2, incidents.Count);
        // The older firing was resolved by its notice; the new firing stays open.
        Assert.Equal([IncidentStatus.Open, IncidentStatus.Resolved],
            incidents.OrderByDescending(i => i.OccurredAt).Select(i => i.Status).ToArray());
    }

    [Theory]
    [InlineData("critical", IncidentSeverity.Critical)]
    [InlineData("PAGE", IncidentSeverity.Critical)]
    [InlineData("error", IncidentSeverity.High)]
    [InlineData("warning", IncidentSeverity.Medium)]
    [InlineData("info", IncidentSeverity.Low)]
    [InlineData(null, IncidentSeverity.Medium)]
    public async Task Severity_comes_from_the_severity_label(string? label, IncidentSeverity expected)
    {
        var (_, projectId, token) = await SetupAsync();
        var labels = new Dictionary<string, string> { ["alertname"] = "A" };
        if (label is not null) labels["severity"] = label;
        await Json(await Send(projectId, token, Payload(Alert(labels: labels))));

        await using var db = fixture.CreateDbContext();
        Assert.Equal(expected, (await db.Incidents.SingleAsync(i => i.ProjectId == projectId)).Severity);
    }

    [Fact]
    public async Task Alerts_for_a_demo_project_open_demo_incidents()
    {
        var (_, projectId, token) = await SetupAsync();
        await using (var db = fixture.CreateDbContext())
        {
            (await db.Projects.SingleAsync(p => p.Id == projectId)).Origin = DataOrigin.Demo;
            await db.SaveChangesAsync();
        }
        await Json(await Send(projectId, token, Payload(Alert()), "grafana"));

        await using var check = fixture.CreateDbContext();
        Assert.Equal(DataOrigin.Demo, (await check.Incidents.SingleAsync(i => i.ProjectId == projectId)).Origin);
    }

    [Fact]
    public async Task Alert_text_is_redacted_bounded_and_an_unknown_service_is_not_registered()
    {
        var (_, projectId, token) = await SetupAsync();
        var alert = Alert(
            labels: new() { ["alertname"] = "A", ["job"] = "unknown-job" },
            annotations: new() { ["summary"] = "password=hunter2secret " + new string('t', 400), ["description"] = new string('d', 30_000) });
        await Json(await Send(projectId, token, Payload(alert)));

        await using var db = fixture.CreateDbContext();
        var incident = await db.Incidents.SingleAsync(i => i.ProjectId == projectId);
        Assert.DoesNotContain("hunter2secret", incident.Title + incident.Description);
        Assert.True(incident.Title.Length <= 300);
        Assert.True(incident.Description.Length <= 20_000);
        Assert.Null(incident.ServiceId);
        Assert.Equal(1, await db.ProjectServices.CountAsync(s => s.ProjectId == projectId));
    }

    [Fact]
    public async Task Only_the_projects_current_alert_token_is_accepted()
    {
        var (owner, projectId, token) = await SetupAsync();
        var (_, otherProject, otherToken) = await SetupAsync();
        var logToken = (await (await owner.PostAsJsonAsync($"/api/v1/projects/{projectId}/tokens", new { name = "logs" }))
            .Content.ReadFromJsonAsync<JsonElement>()).GetProperty("value").GetString()!;
        var body = Payload(Alert());

        foreach (var wrong in new[] { null, "hopa_nope", otherToken, logToken })
            Assert.Equal(HttpStatusCode.Unauthorized, (await Send(projectId, wrong, body)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Send(Guid.NewGuid(), token, body)).StatusCode);

        // An alert token cannot ingest logs.
        var ingest = fixture.CreateClient();
        ingest.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        Assert.Equal(HttpStatusCode.Unauthorized, (await ingest.PostAsJsonAsync($"/api/v1/projects/{projectId}/logs", new
        {
            source = "t",
            records = new[] { new { timestamp = DateTimeOffset.UtcNow.AddMinutes(-1), level = "error", service = "billing", message = "x" } }
        })).StatusCode);

        var replaced = await AlertTokenAsync(owner, projectId);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Send(projectId, token, body)).StatusCode);
        await Json(await Send(projectId, replaced, body));
        Assert.Equal(HttpStatusCode.NoContent, (await owner.DeleteAsync($"/api/v1/projects/{projectId}/alert-token")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Send(projectId, replaced, body)).StatusCode);

        await using var db = fixture.CreateDbContext();
        Assert.Equal(0, await db.Incidents.CountAsync(i => i.ProjectId == otherProject));
    }

    [Fact]
    public async Task The_token_is_owner_managed_stored_as_a_hash_and_audited_without_its_value()
    {
        var (owner, projectId, token) = await SetupAsync();
        var (member, memberId) = await fixture.CreateSignedInClientAsync();
        var (stranger, _) = await fixture.CreateSignedInClientAsync();
        await using (var db = fixture.CreateDbContext())
        {
            db.ProjectMembers.Add(new ProjectMember { ProjectId = projectId, UserId = memberId, Role = ProjectRole.Member });
            await db.SaveChangesAsync();
        }
        var path = $"/api/v1/projects/{projectId}/alert-token";

        Assert.Equal(HttpStatusCode.Forbidden, (await member.GetAsync(path)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await member.PostAsync(path, null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await member.DeleteAsync(path)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.GetAsync(path)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.PostAsync(path, null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.DeleteAsync(path)).StatusCode);

        var status = await owner.GetStringAsync(path);
        Assert.DoesNotContain(token, status);
        await owner.DeleteAsync(path);

        await using var check = fixture.CreateDbContext();
        var audit = await check.AuditEvents.Where(a => a.ProjectId == projectId && a.Action.StartsWith("alert_token.")).ToListAsync();
        Assert.Equal(2, audit.Count);
        Assert.DoesNotContain(token, JsonSerializer.Serialize(audit));
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("""{"alerts":[]}""")]
    [InlineData("""{"alerts":"x"}""")]
    [InlineData("""{"alerts":[1]}""")]
    public async Task A_body_without_alerts_is_a_validation_error(string body)
    {
        var (_, projectId, token) = await SetupAsync();
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(projectId, token, body)).StatusCode);
    }

    [Fact]
    public async Task More_than_100_alerts_are_refused_and_nothing_is_stored()
    {
        var (_, projectId, token) = await SetupAsync();
        var many = Enumerable.Range(0, 101).Select(i => Alert(fingerprint: $"m{i}")).ToArray();
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(projectId, token, Payload(many))).StatusCode);
        await using var db = fixture.CreateDbContext();
        Assert.Equal(0, await db.Incidents.CountAsync(i => i.ProjectId == projectId));
    }
}
