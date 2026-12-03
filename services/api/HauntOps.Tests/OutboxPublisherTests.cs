using System.Text.Json;
using HauntOps.Api.Realtime;
using HauntOps.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HauntOps.Tests;

[Collection("postgres")]
public class OutboxPublisherTests(PostgresFixture fixture)
{
    [Fact]
    public async Task Publish_batch_marks_the_outbox_row_for_a_persisted_event_published()
    {
        var outboxId = Guid.NewGuid();
        await using (var db = fixture.CreateDbContext())
        {
            var project = new Project { Id = Guid.NewGuid(), Name = "outbox", CreatedAt = DateTimeOffset.UtcNow, Origin = DataOrigin.Demo };
            var incident = new Incident
            {
                Id = Guid.NewGuid(), ProjectId = project.Id, Title = "t", Description = "d",
                Severity = IncidentSeverity.Low, Origin = DataOrigin.Demo, CreatedAt = DateTimeOffset.UtcNow
            };
            var investigation = new Investigation { Id = Guid.NewGuid(), ProjectId = project.Id, IncidentId = incident.Id, CreatedAt = DateTimeOffset.UtcNow };
            var evt = new IncidentEvent
            {
                Id = Guid.NewGuid(), ProjectId = project.Id, IncidentId = incident.Id, InvestigationId = investigation.Id,
                Type = "test.outbox", Origin = DataOrigin.Demo, CreatedAt = DateTimeOffset.UtcNow
            };
            db.AddRange(project, incident, investigation, evt);
            db.OutboxMessages.Add(new OutboxMessage
            {
                Id = outboxId, ProjectId = project.Id, Type = "incident_event.persisted",
                Payload = JsonSerializer.Serialize(new { eventId = evt.Id }), CreatedAt = DateTimeOffset.UtcNow
            });
            await db.SaveChangesAsync();
        }

        // The background publisher may get there first; either way the row must end up published exactly once.
        await fixture.Services.GetRequiredService<OutboxPublisher>().PublishBatchAsync(CancellationToken.None);

        await using var check = fixture.CreateDbContext();
        var row = await check.OutboxMessages.SingleAsync(o => o.Id == outboxId);
        Assert.NotNull(row.PublishedAt);
        Assert.Equal(0, row.Attempts);
    }
}
