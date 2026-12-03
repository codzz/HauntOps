using System.Text.Json;
using HauntOps.Contracts.IncidentEventSchema;
using HauntOps.Domain;

namespace HauntOps.Api.Investigations;

/// <summary>Maps persisted events to the shared contract (contracts/incident-event.schema.json).</summary>
public static class EventMessages
{
    public static IncidentEventMessage ToMessage(IncidentEvent e) => new()
    {
        SchemaVersion = 1,
        Id = e.Id,
        Sequence = e.Sequence,
        ProjectId = e.ProjectId,
        IncidentId = e.IncidentId,
        InvestigationId = e.InvestigationId,
        Type = e.Type,
        Payload = JsonDocument.Parse(e.Payload).RootElement.Clone(),
        Origin = e.Origin switch
        {
            DataOrigin.Demo => IncidentEventMessageOrigin.Demo,
            DataOrigin.Recorded => IncidentEventMessageOrigin.Recorded,
            _ => IncidentEventMessageOrigin.Live
        },
        CreatedAt = e.CreatedAt
    };
}

/// <summary>Outbox rows that tell the publisher an event was persisted and must be broadcast.</summary>
public static class OutboxMessages
{
    public const string EventPersistedType = "incident_event.persisted";

    public static OutboxMessage ForEvent(IncidentEvent e, DateTimeOffset now) => new()
    {
        Id = Guid.NewGuid(),
        ProjectId = e.ProjectId,
        Type = EventPersistedType,
        Payload = JsonSerializer.Serialize(new { eventId = e.Id }),
        CreatedAt = now
    };
}
