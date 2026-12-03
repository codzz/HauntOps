using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using HauntOps.Domain;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.EntityFrameworkCore;
using NJsonSchema;

namespace HauntOps.Tests;

[Collection("postgres")]
public class InvestigationTests(PostgresFixture fixture)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    [Fact]
    public async Task Investigate_commits_investigation_job_event_and_outbox_together_with_a_valid_payload()
    {
        var (client, userId) = await fixture.CreateSignedInClientAsync();
        var incidentId = await CreateIncidentAsync(client);

        var response = await client.PostAsync($"/api/v1/incidents/{incidentId}/investigate", null);
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var investigation = (await response.Content.ReadFromJsonAsync<InvestigationView>(Json))!;
        Assert.Equal(InvestigationStatus.Queued, investigation.Status);
        Assert.Equal(DataOrigin.Recorded, investigation.ModelOrigin); // default replay mode is labelled as recorded

        await using var db = fixture.CreateDbContext();
        var job = await db.InvestigationJobs.SingleAsync(j => j.InvestigationId == investigation.Id);
        var evt = await db.IncidentEvents.SingleAsync(e => e.InvestigationId == investigation.Id);
        var outbox = (await db.OutboxMessages.ToListAsync()).Where(o => o.Payload.Contains(evt.Id.ToString())).ToList();
        var incident = await db.Incidents.SingleAsync(i => i.Id == incidentId);

        Assert.Equal(JobStatus.Queued, job.Status);
        Assert.Equal("investigation.queued", evt.Type);
        Assert.Single(outbox);
        Assert.Equal(IncidentStatus.Investigating, incident.Status);
        // All rows were written in the same transaction, so they share one commit; ids line up across tables.
        Assert.Equal(job.ProjectId, evt.ProjectId);

        // The job payload must validate against the shared contract the worker reads.
        var schema = await JsonSchema.FromFileAsync(ContractPath("investigation-job-payload.schema.json"));
        var errors = schema.Validate(job.Payload);
        Assert.Empty(errors);
        using var payload = JsonDocument.Parse(job.Payload);
        Assert.Equal(investigation.Id, payload.RootElement.GetProperty("investigationId").GetGuid());
        Assert.Equal(userId, payload.RootElement.GetProperty("requestedBy").GetGuid());
    }

    [Fact]
    public async Task Event_messages_validate_against_the_event_contract()
    {
        var (client, _) = await fixture.CreateSignedInClientAsync();
        var investigationId = await StartInvestigationAsync(client, await CreateIncidentAsync(client));
        var body = await client.GetStringAsync($"/api/v1/investigations/{investigationId}/events");
        var schema = await JsonSchema.FromFileAsync(ContractPath("incident-event.schema.json"));
        using var doc = JsonDocument.Parse(body);
        Assert.Equal(1, doc.RootElement.GetArrayLength());
        foreach (var item in doc.RootElement.EnumerateArray())
            Assert.Empty(schema.Validate(item.GetRawText()));
    }

    [Fact]
    public async Task Investigate_is_idempotent_while_an_investigation_is_active()
    {
        var (client, _) = await fixture.CreateSignedInClientAsync();
        var incidentId = await CreateIncidentAsync(client);

        var first = await client.PostAsync($"/api/v1/incidents/{incidentId}/investigate", null);
        var second = await client.PostAsync($"/api/v1/incidents/{incidentId}/investigate", null);
        Assert.Equal(HttpStatusCode.Accepted, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        var a = (await first.Content.ReadFromJsonAsync<InvestigationView>(Json))!;
        var b = (await second.Content.ReadFromJsonAsync<InvestigationView>(Json))!;
        Assert.Equal(a.Id, b.Id);

        await using var db = fixture.CreateDbContext();
        Assert.Equal(1, await db.Investigations.CountAsync(v => v.IncidentId == incidentId));
        Assert.Equal(1, await db.InvestigationJobs.CountAsync(j => j.InvestigationId == a.Id));
    }

    [Fact]
    public async Task Concurrent_investigate_requests_create_exactly_one_investigation()
    {
        var (client, _) = await fixture.CreateSignedInClientAsync();
        var incidentId = await CreateIncidentAsync(client);

        var responses = await Task.WhenAll(Enumerable.Range(0, 8)
            .Select(_ => client.PostAsync($"/api/v1/incidents/{incidentId}/investigate", null)));
        Assert.All(responses, r => Assert.True(r.StatusCode is HttpStatusCode.Accepted or HttpStatusCode.OK, $"unexpected {r.StatusCode}"));
        var ids = new HashSet<Guid>();
        foreach (var r in responses) ids.Add((await r.Content.ReadFromJsonAsync<InvestigationView>(Json))!.Id);
        Assert.Single(ids);

        await using var db = fixture.CreateDbContext();
        Assert.Equal(1, await db.Investigations.CountAsync(v => v.IncidentId == incidentId));
        Assert.Equal(1, await db.InvestigationJobs.CountAsync(j => j.InvestigationId == ids.First()));
        Assert.Equal(1, await db.IncidentEvents.CountAsync(e => e.InvestigationId == ids.First()));
    }

    [Fact]
    public async Task A_new_investigation_can_start_after_the_previous_one_finished()
    {
        var (client, _) = await fixture.CreateSignedInClientAsync();
        var incidentId = await CreateIncidentAsync(client);
        var first = await StartInvestigationAsync(client, incidentId);
        await using (var db = fixture.CreateDbContext())
        {
            var v = await db.Investigations.SingleAsync(x => x.Id == first);
            v.Status = InvestigationStatus.Completed;
            await db.SaveChangesAsync();
        }
        var second = await StartInvestigationAsync(client, incidentId);
        Assert.NotEqual(first, second);

        // The incident's investigation list returns newest first, with job state.
        var list = await client.GetFromJsonAsync<List<InvestigationListView>>($"/api/v1/incidents/{incidentId}/investigations", Json);
        Assert.Equal([second, first], list!.Select(v => v.Id));
        Assert.Equal(JobStatus.Queued, list[0].JobStatus);
        var single = await client.GetFromJsonAsync<InvestigationListView>($"/api/v1/investigations/{second}", Json);
        Assert.Equal(second, single!.Id);
    }

    private record InvestigationListView(Guid Id, InvestigationStatus Status, JobStatus? JobStatus);

    [Fact]
    public async Task Investigations_and_events_are_isolated_between_projects()
    {
        var (alice, _) = await fixture.CreateSignedInClientAsync();
        var (bob, _) = await fixture.CreateSignedInClientAsync();
        var bobIncident = await CreateIncidentAsync(bob);
        var bobInvestigation = await StartInvestigationAsync(bob, bobIncident);

        Assert.Equal(HttpStatusCode.NotFound, (await alice.PostAsync($"/api/v1/incidents/{bobIncident}/investigate", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await alice.GetAsync($"/api/v1/incidents/{bobIncident}/investigations")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await alice.GetAsync($"/api/v1/investigations/{bobInvestigation}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await alice.GetAsync($"/api/v1/investigations/{bobInvestigation}/events")).StatusCode);

        var dash = await alice.GetFromJsonAsync<JsonElement>("/api/v1/dashboard", Json);
        Assert.DoesNotContain(dash.GetProperty("recentEvents").EnumerateArray(),
            e => e.GetProperty("investigationId").GetGuid() == bobInvestigation);

        // The hub refuses to join another project's investigation.
        await using var hub = await ConnectHubAsync(alice);
        await Assert.ThrowsAsync<HubException>(() => hub.InvokeAsync("JoinInvestigation", bobInvestigation));
    }

    [Fact]
    public async Task Events_are_returned_in_sequence_order_and_after_sequence_resumes_without_gaps_or_duplicates()
    {
        var (client, _) = await fixture.CreateSignedInClientAsync();
        var incidentId = await CreateIncidentAsync(client);
        var investigationId = await StartInvestigationAsync(client, incidentId);

        // Append more events the way the worker will: event row plus outbox row.
        await using (var db = fixture.CreateDbContext())
        {
            var v = await db.Investigations.SingleAsync(x => x.Id == investigationId);
            for (var i = 0; i < 4; i++)
            {
                db.IncidentEvents.Add(new IncidentEvent
                {
                    Id = Guid.NewGuid(), ProjectId = v.ProjectId, IncidentId = v.IncidentId, InvestigationId = v.Id,
                    Type = $"test.step_{i}", Origin = DataOrigin.Recorded, CreatedAt = DateTimeOffset.UtcNow
                });
                await db.SaveChangesAsync();
            }
        }

        var all = await client.GetFromJsonAsync<List<EventView>>($"/api/v1/investigations/{investigationId}/events", Json);
        Assert.Equal(5, all!.Count);
        Assert.Equal(all.Select(e => e.Sequence).OrderBy(s => s), all.Select(e => e.Sequence));
        Assert.Equal("investigation.queued", all[0].Type);

        var resumed = await client.GetFromJsonAsync<List<EventView>>(
            $"/api/v1/investigations/{investigationId}/events?afterSequence={all[1].Sequence}", Json);
        Assert.Equal(all.Skip(2).Select(e => e.Id), resumed!.Select(e => e.Id));
    }

    [Fact]
    public async Task Persisted_events_are_broadcast_over_signalr_and_the_outbox_row_is_marked_published()
    {
        var (client, _) = await fixture.CreateSignedInClientAsync();
        var incidentId = await CreateIncidentAsync(client);

        // Create the investigation with no outbox publish yet, then subscribe, then let the publisher run.
        var investigationId = await StartInvestigationAsync(client, incidentId);
        await using var hub = await ConnectHubAsync(client);
        var received = new System.Collections.Concurrent.ConcurrentQueue<JsonElement>();
        hub.On<JsonElement>("investigationEvent", e => received.Enqueue(e));
        await hub.InvokeAsync("JoinInvestigation", investigationId);

        // Add a second event after joining; the publisher must deliver it live.
        Guid newEventId;
        await using (var db = fixture.CreateDbContext())
        {
            var v = await db.Investigations.SingleAsync(x => x.Id == investigationId);
            var e = new IncidentEvent
            {
                Id = Guid.NewGuid(), ProjectId = v.ProjectId, IncidentId = v.IncidentId, InvestigationId = v.Id,
                Type = "test.live_delivery", Origin = DataOrigin.Recorded, CreatedAt = DateTimeOffset.UtcNow
            };
            db.IncidentEvents.Add(e);
            db.OutboxMessages.Add(new OutboxMessage
            {
                Id = Guid.NewGuid(), ProjectId = v.ProjectId, Type = "incident_event.persisted",
                Payload = JsonSerializer.Serialize(new { eventId = e.Id }), CreatedAt = DateTimeOffset.UtcNow
            });
            await db.SaveChangesAsync();
            newEventId = e.Id;
        }

        // 1. The publisher marks the outbox row published (proves it ran and the broadcast did not throw).
        OutboxMessage? row = null;
        for (var i = 0; i < 75 && row?.PublishedAt is null; i++)
        {
            await Task.Delay(200);
            await using var db = fixture.CreateDbContext();
            row = (await db.OutboxMessages.ToListAsync()).Single(o => o.Payload.Contains(newEventId.ToString()));
        }
        Assert.True(row?.PublishedAt is not null, $"Outbox row not published (attempts={row?.Attempts}).");

        // 2. The subscribed client received that event (it may also receive the earlier queued event).
        JsonElement? message = null;
        for (var i = 0; i < 50 && message is null; i++)
        {
            message = received.Cast<JsonElement?>().FirstOrDefault(m => m!.Value.GetProperty("id").GetGuid() == newEventId);
            if (message is null) await Task.Delay(200);
        }
        Assert.True(message is not null, $"Outbox row was published but the event did not arrive over SignalR ({received.Count} other messages received).");
        Assert.Equal("test.live_delivery", message!.Value.GetProperty("type").GetString());
        Assert.Equal("Recorded", message.Value.GetProperty("origin").GetString());
    }

    private async Task<HubConnection> ConnectHubAsync(HttpClient signedInClient)
    {
        // Reuse the session cookie of a signed-in client. The test server only supports long polling.
        var me = await signedInClient.GetAsync("/api/v1/auth/me");
        me.EnsureSuccessStatusCode();
        var cookie = fixture.SessionCookieFor(signedInClient);
        var connection = new HubConnectionBuilder()
            .WithUrl(new Uri(fixture.Server.BaseAddress, "api/hubs/investigations"), o =>
            {
                o.Transports = HttpTransportType.LongPolling;
                o.HttpMessageHandlerFactory = _ => fixture.Server.CreateHandler();
                o.Headers["Cookie"] = cookie;
            })
            .Build();
        await connection.StartAsync();
        return connection;
    }

    private static async Task<Guid> CreateIncidentAsync(HttpClient client)
    {
        var project = await client.PostAsJsonAsync("/api/v1/projects", new { name = "Investigation test project" });
        var projectId = (await project.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var incident = await client.PostAsJsonAsync("/api/v1/incidents",
            new { projectId, title = "Investigation test incident", description = "test", severity = "High" });
        Assert.Equal(HttpStatusCode.Created, incident.StatusCode);
        return (await incident.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private static async Task<Guid> StartInvestigationAsync(HttpClient client, Guid incidentId)
    {
        var response = await client.PostAsync($"/api/v1/incidents/{incidentId}/investigate", null);
        Assert.True(response.StatusCode is HttpStatusCode.Accepted or HttpStatusCode.OK);
        return (await response.Content.ReadFromJsonAsync<InvestigationView>(Json))!.Id;
    }

    private static string ContractPath(string file)
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "contracts", file);
            if (File.Exists(candidate)) return candidate;
        }
        throw new FileNotFoundException($"Could not find contracts/{file} above {AppContext.BaseDirectory}.");
    }

    private record InvestigationView(Guid Id, InvestigationStatus Status, DataOrigin ModelOrigin);
    private record EventView(Guid Id, long Sequence, string Type);
}
