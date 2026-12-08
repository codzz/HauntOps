using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HauntOps.Api.Investigations;
using HauntOps.Api.Realtime;
using HauntOps.Contracts.IncidentEventSchema;
using HauntOps.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace HauntOps.Tests;

/// <summary>
/// Live updates that fail to broadcast are retried with backoff instead of being dropped, and administrators can retry
/// the ones that used all their attempts. The test publisher runs on a clock set ahead of the real one, so the API's own
/// background publisher (on the real clock) leaves the test's message alone until it is retried.
/// </summary>
[Collection("postgres")]
public class OutboxRetryTests(PostgresFixture fixture)
{
    private sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class FailingBroadcaster : IEventBroadcaster
    {
        public int Calls { get; private set; }
        public Task BroadcastAsync(IncidentEventMessage message, CancellationToken ct)
        {
            Calls++;
            throw new InvalidOperationException("Broadcast failed (test).");
        }
    }

    private async Task<Guid> SeedMessageAsync(DateTimeOffset notBefore)
    {
        var (session, _) = await fixture.CreateSignedInClientAsync(null, false, DataOrigin.Live);
        var projectId = (await (await session.PostAsJsonAsync("/api/v1/projects", new { name = "Outbox project" })).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var incidentId = (await (await session.PostAsJsonAsync("/api/v1/incidents",
            new { projectId, title = "Outbox incident", description = "test data", severity = "Low" })).Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        await using var db = fixture.CreateDbContext();
        var investigation = new Investigation { Id = Guid.NewGuid(), ProjectId = projectId, IncidentId = incidentId, CreatedAt = DateTimeOffset.UtcNow };
        db.Investigations.Add(investigation);
        var evt = new IncidentEvent
        {
            Id = Guid.NewGuid(), ProjectId = projectId, IncidentId = incidentId, InvestigationId = investigation.Id, Type = "investigation.started",
            Payload = "{}", CreatedAt = DateTimeOffset.UtcNow
        };
        db.IncidentEvents.Add(evt);
        var message = new OutboxMessage
        {
            Id = Guid.NewGuid(), ProjectId = projectId, Type = OutboxMessages.EventPersistedType, Payload = JsonSerializer.Serialize(new { eventId = evt.Id }),
            CreatedAt = DateTimeOffset.UtcNow, NextAttemptAt = notBefore
        };
        db.OutboxMessages.Add(message);
        await db.SaveChangesAsync();
        return message.Id;
    }

    private OutboxPublisher Publisher(IEventBroadcaster broadcaster, TimeProvider clock) =>
        new(fixture.Services.GetRequiredService<IServiceScopeFactory>(), broadcaster, fixture.Services.GetRequiredService<IConfiguration>(),
            NullLogger<OutboxPublisher>.Instance, clock);

    private async Task<OutboxMessage> ReadAsync(Guid id)
    {
        await using var db = fixture.CreateDbContext();
        return await db.OutboxMessages.AsNoTracking().SingleAsync(m => m.Id == id);
    }

    [Fact]
    public async Task A_failed_broadcast_waits_longer_each_time_and_is_not_dropped()
    {
        var future = DateTimeOffset.UtcNow.AddHours(1);
        var id = await SeedMessageAsync(future);
        var clock = new Clock(future.AddMinutes(1));
        var failing = new FailingBroadcaster();
        var publisher = Publisher(failing, clock);

        await publisher.PublishBatchAsync(CancellationToken.None);
        var first = await ReadAsync(id);
        Assert.Equal(1, first.Attempts);
        Assert.Null(first.PublishedAt);
        Assert.Equal(clock.Now.AddSeconds(2), first.NextAttemptAt!.Value, TimeSpan.FromSeconds(1));

        // Not due yet: skipped, no broadcast.
        var calls = failing.Calls;
        await publisher.PublishBatchAsync(CancellationToken.None);
        Assert.Equal(calls, failing.Calls);

        clock.Now = first.NextAttemptAt!.Value.AddSeconds(1);
        await publisher.PublishBatchAsync(CancellationToken.None);
        var second = await ReadAsync(id);
        Assert.Equal(2, second.Attempts);
        Assert.Equal(clock.Now.AddSeconds(4), second.NextAttemptAt!.Value, TimeSpan.FromSeconds(1));
    }

    [Fact]
    public async Task After_every_attempt_it_is_undeliverable_and_an_administrator_can_retry_it()
    {
        var future = DateTimeOffset.UtcNow.AddHours(1);
        var id = await SeedMessageAsync(future);
        var clock = new Clock(future.AddMinutes(1));
        var publisher = Publisher(new FailingBroadcaster(), clock);
        for (var i = 0; i < OutboxPublisher.MaxAttempts; i++)
        {
            await publisher.PublishBatchAsync(CancellationToken.None);
            clock.Now = clock.Now.AddHours(1);
        }
        var dead = await ReadAsync(id);
        Assert.Equal(OutboxPublisher.MaxAttempts, dead.Attempts);
        Assert.Null(dead.PublishedAt);

        var admin = (await fixture.CreateSignedInClientAsync(isAdmin: true)).Client;
        var status = await (await admin.GetAsync("/api/v1/admin/status")).Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(status.GetProperty("liveUpdatesUndeliverable").GetInt32() >= 1);

        var (user, _) = await fixture.CreateSignedInClientAsync(null, false, DataOrigin.Live);
        Assert.Equal(HttpStatusCode.Forbidden, (await user.PostAsync("/api/v1/admin/live-updates/retry", null)).StatusCode);
        var retried = await admin.PostAsync("/api/v1/admin/live-updates/retry", null);
        Assert.Equal(HttpStatusCode.OK, retried.StatusCode);
        Assert.True((await retried.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("retried").GetInt32() >= 1);

        // The API's own publisher now delivers it.
        var deadline = DateTime.UtcNow.AddSeconds(15);
        OutboxMessage current;
        do
        {
            await Task.Delay(250);
            current = await ReadAsync(id);
        } while (current.PublishedAt is null && DateTime.UtcNow < deadline);
        Assert.NotNull(current.PublishedAt);
        await using var db = fixture.CreateDbContext();
        Assert.True(await db.AuditEvents.AnyAsync(a => a.Action == "live_updates.retried"));
    }
}
