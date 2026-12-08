using System.Text.Json;
using HauntOps.Api.Investigations;
using HauntOps.Contracts.IncidentEventSchema;
using HauntOps.Domain;
using HauntOps.Infrastructure.Persistence;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace HauntOps.Api.Realtime;

/// <summary>
/// Delivers persisted events to clients. This is the messaging seam: a Redis Streams implementation
/// could replace it later without touching the code that writes events and outbox rows.
/// </summary>
public interface IEventBroadcaster
{
    Task BroadcastAsync(IncidentEventMessage message, CancellationToken ct);
}

public class SignalREventBroadcaster(IHubContext<InvestigationHub> hub) : IEventBroadcaster
{
    public Task BroadcastAsync(IncidentEventMessage message, CancellationToken ct) =>
        message.InvestigationId is { } id
            ? hub.Clients.Group(InvestigationHub.GroupName(id)).SendAsync(InvestigationHub.EventMethod, message, ct)
            : Task.CompletedTask;
}

/// <summary>
/// Polls outbox_messages and broadcasts the events they reference, then marks them published.
/// Rows are claimed with FOR UPDATE SKIP LOCKED, so several API instances can run this safely.
/// Delivery is at least once: a crash between broadcast and commit re-sends, and clients de-duplicate by event id.
/// </summary>
public class OutboxPublisher(IServiceScopeFactory scopes, IEventBroadcaster broadcaster, IConfiguration config, ILogger<OutboxPublisher> logger,
    TimeProvider time) : BackgroundService
{
    private const int BatchSize = 50;
    /// <summary>After this many failed broadcasts a message is undeliverable until an administrator retries it.</summary>
    public const int MaxAttempts = 20;
    private const int MaxBackoffSeconds = 600;

    /// <summary>2, 4, 8 … seconds after each failure, at most ten minutes.</summary>
    public static TimeSpan Backoff(int attempts) => TimeSpan.FromSeconds(Math.Min(Math.Pow(2, Math.Min(attempts, 20)), MaxBackoffSeconds));

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var interval = TimeSpan.FromMilliseconds(config.GetValue("Outbox:PollIntervalMs", 500));
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var published = await PublishBatchAsync(stoppingToken);
                if (published == BatchSize) continue; // more may be waiting
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Outbox publish cycle failed; retrying.");
            }
            await Task.Delay(interval, stoppingToken).ContinueWith(_ => { }, CancellationToken.None);
        }
    }

    public async Task<int> PublishBatchAsync(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<HauntOpsDbContext>();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var now = time.GetUtcNow();

        var batch = await db.OutboxMessages
            .FromSql($"""
                SELECT * FROM outbox_messages
                WHERE published_at IS NULL AND attempts < {MaxAttempts} AND (next_attempt_at IS NULL OR next_attempt_at <= {now})
                ORDER BY created_at, id
                LIMIT {BatchSize}
                FOR UPDATE SKIP LOCKED
                """)
            .ToListAsync(ct);
        if (batch.Count == 0) return 0;

        var eventIds = batch
            .Where(m => m.Type == OutboxMessages.EventPersistedType)
            .Select(m => EventIdOf(m))
            .Where(id => id is not null)
            .Select(id => id!.Value)
            .ToList();
        var events = await db.IncidentEvents.Where(e => eventIds.Contains(e.Id)).ToDictionaryAsync(e => e.Id, ct);

        foreach (var message in batch)
        {
            try
            {
                if (message.Type == OutboxMessages.EventPersistedType && EventIdOf(message) is { } id && events.TryGetValue(id, out var e))
                    await broadcaster.BroadcastAsync(EventMessages.ToMessage(e), ct);
                else
                    logger.LogWarning("Outbox message {Id} of type {Type} has nothing to publish; marking it done.", message.Id, message.Type);
                message.PublishedAt = now;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                message.Attempts++;
                message.NextAttemptAt = now + Backoff(message.Attempts);
                logger.LogWarning(ex, "Broadcast failed for outbox message {Id} (attempt {Attempt} of {Max}).", message.Id, message.Attempts, MaxAttempts);
            }
        }

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return batch.Count;
    }

    private static Guid? EventIdOf(OutboxMessage m)
    {
        try
        {
            using var doc = JsonDocument.Parse(m.Payload);
            return doc.RootElement.TryGetProperty("eventId", out var v) && v.TryGetGuid(out var g) ? g : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
