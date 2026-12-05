using HauntOps.Domain;

namespace HauntOps.Api.Detection;

/// <summary>
/// A project's log detection settings. Levels are the lowercase names used by log ingestion (warn, error, fatal).
/// UpdatedAt is null while the project still uses the defaults (no row stored yet).
/// </summary>
public record DetectionSettingsDto(bool Enabled, string MinimumLevel, int Threshold, int WindowMinutes, int LookBackHours,
    int CooldownMinutes, DateTimeOffset? UpdatedAt, Guid? UpdatedBy);

/// <summary>A validated PUT body. Built by <see cref="DetectionEndpoints"/> from an allow-listed JSON object.</summary>
public record UpdateDetectionSettingsRequest(bool Enabled, LogSeverity MinimumLevel, int Threshold, int WindowMinutes,
    int LookBackHours, int CooldownMinutes);

/// <summary>Progress of the one-time scan over logs stored before detection was turned on.</summary>
public record LookBackStatusDto(LookBackState State, bool Due, DateTimeOffset? From, DateTimeOffset? Until, long Scanned, int Opened);

/// <summary>
/// What the log detector did for a project. Values come from the worker's detector_states row only; a project whose
/// detector has never run gets zeros and nulls (LastRunAt null), never invented progress.
/// </summary>
public record DetectorStatusDto(
    DateTimeOffset? LastRunAt, DateTimeOffset? LastSuccessAt, DateTimeOffset? NextRunAt,
    long RecordsScannedLast, long RecordsScannedTotal,
    int IncidentsOpenedLast, long IncidentsOpenedTotal,
    int BurstsLinkedLast, long BurstsLinkedTotal,
    int BurstsLimitedLast, long BurstsLimitedTotal,
    bool Pending, string? LastError, DateTimeOffset? LastErrorAt,
    LookBackStatusDto LookBack);

/// <summary>Response of GET and PUT /api/v1/projects/{id}/detection/settings.</summary>
public record DetectionOverviewDto(DetectionSettingsDto Settings, DetectorStatusDto Status);

/// <summary>One burst the detector found and the incident it opened or linked to (null when not opened).</summary>
public record DetectionRecordDto(
    Guid Id, Guid? IncidentId, string Service, string MessagePattern,
    DateTimeOffset WindowStart, DateTimeOffset WindowEnd, int WindowMinutes, int Threshold,
    int RecordCount, string HighestLevel, DateTimeOffset FirstLoggedAt, DateTimeOffset LastLoggedAt,
    LogDetectionOutcome Outcome, bool FromLookBack, DataOrigin Origin, DateTimeOffset CreatedAt);

/// <summary>A stored log record that formed a burst. The message is redacted before it is returned.</summary>
public record MatchingLogRecordDto(Guid Id, DateTimeOffset LoggedAt, string Level, string Service, string Message, DataOrigin Origin);

public static class DetectionLevels
{
    /// <summary>The lowercase level name used by log ingestion and by these endpoints.</summary>
    public static string Name(LogSeverity level) => level.ToString().ToLowerInvariant();
}
