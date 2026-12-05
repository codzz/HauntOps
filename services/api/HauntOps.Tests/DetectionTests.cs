using HauntOps.Domain;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace HauntOps.Tests;

/// <summary>Database constraints behind the log detector: one detection per burst, per-project scoping and cleanup.</summary>
[Collection("postgres")]
public class DetectionTests(PostgresFixture fixture)
{
    private static readonly DateTimeOffset WindowStart = new(2026, 2, 6, 14, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Detection_record_is_unique_per_project_service_pattern_and_window()
    {
        _ = fixture.CreateClient(); // ensure the host (and its migrations) ran
        var projectId = await SeedProjectAsync();
        await using (var db = fixture.CreateDbContext())
        {
            db.DetectionRecords.Add(NewDetectionRecord(projectId, "checkout", "timeout after <n>ms", WindowStart));
            await db.SaveChangesAsync();
        }

        await using var second = fixture.CreateDbContext();
        second.DetectionRecords.Add(NewDetectionRecord(projectId, "checkout", "timeout after <n>ms", WindowStart));
        var ex = await Assert.ThrowsAsync<DbUpdateException>(() => second.SaveChangesAsync());
        var pg = Assert.IsType<PostgresException>(ex.InnerException);
        Assert.Equal(PostgresErrorCodes.UniqueViolation, pg.SqlState);
        Assert.Equal("ix_detection_records_project_id_service_message_pattern_window", pg.ConstraintName);
    }

    [Fact]
    public async Task Same_service_pattern_and_window_in_two_projects_are_both_stored()
    {
        _ = fixture.CreateClient();
        var projectA = await SeedProjectAsync();
        var projectB = await SeedProjectAsync();
        await using (var db = fixture.CreateDbContext())
        {
            db.DetectionRecords.Add(NewDetectionRecord(projectA, "checkout", "timeout after <n>ms", WindowStart));
            db.DetectionRecords.Add(NewDetectionRecord(projectB, "checkout", "timeout after <n>ms", WindowStart));
            await db.SaveChangesAsync();
        }

        await using var check = fixture.CreateDbContext();
        Assert.Equal(1, await check.DetectionRecords.CountAsync(d => d.ProjectId == projectA));
        Assert.Equal(1, await check.DetectionRecords.CountAsync(d => d.ProjectId == projectB));
    }

    [Fact]
    public async Task Detected_incident_idempotency_key_is_unique_within_a_project_only()
    {
        _ = fixture.CreateClient();
        var projectA = await SeedProjectAsync();
        var projectB = await SeedProjectAsync();
        // Shape of the detector's key: auto:logs:<sha256 hex>. The value itself is arbitrary here.
        var key = "auto:logs:" + new string('a', 64);
        await using (var db = fixture.CreateDbContext())
        {
            db.Incidents.Add(NewAutoIncident(projectA, key));
            db.Incidents.Add(NewAutoIncident(projectB, key));
            await db.SaveChangesAsync();
        }

        await using var second = fixture.CreateDbContext();
        second.Incidents.Add(NewAutoIncident(projectA, key));
        var ex = await Assert.ThrowsAsync<DbUpdateException>(() => second.SaveChangesAsync());
        Assert.Equal(PostgresErrorCodes.UniqueViolation, Assert.IsType<PostgresException>(ex.InnerException).SqlState);
    }

    [Fact]
    public async Task Deleting_a_project_removes_its_detection_settings_state_records_and_links()
    {
        _ = fixture.CreateClient();
        var projectId = await SeedProjectAsync();
        var otherProjectId = await SeedProjectAsync();
        var (recordId, logId) = await SeedDetectionDataAsync(projectId);
        var (otherRecordId, otherLogId) = await SeedDetectionDataAsync(otherProjectId);

        // Delete in the database so the foreign keys' ON DELETE CASCADE does the work, not EF's change tracker.
        await using (var db = fixture.CreateDbContext())
            Assert.Equal(1, await db.Projects.Where(p => p.Id == projectId).ExecuteDeleteAsync());

        await using var check = fixture.CreateDbContext();
        Assert.False(await check.DetectionSettings.AnyAsync(s => s.ProjectId == projectId));
        Assert.False(await check.DetectorStates.AnyAsync(s => s.ProjectId == projectId));
        Assert.False(await check.DetectionRecords.AnyAsync(d => d.ProjectId == projectId));
        Assert.False(await check.DetectionRecordLogs.AnyAsync(l => l.DetectionRecordId == recordId || l.LogRecordId == logId));

        // The other project's rows are untouched.
        Assert.True(await check.DetectionSettings.AnyAsync(s => s.ProjectId == otherProjectId));
        Assert.True(await check.DetectorStates.AnyAsync(s => s.ProjectId == otherProjectId));
        Assert.True(await check.DetectionRecords.AnyAsync(d => d.Id == otherRecordId));
        Assert.True(await check.DetectionRecordLogs.AnyAsync(l => l.DetectionRecordId == otherRecordId && l.LogRecordId == otherLogId));
    }

    [Fact]
    public async Task Deleting_the_user_who_last_updated_settings_keeps_the_settings_and_clears_updated_by()
    {
        _ = fixture.CreateClient();
        var projectId = await SeedProjectAsync();
        var user = new User
        {
            Id = Guid.NewGuid(), Email = $"detection-{Guid.NewGuid():N}@example.test", DisplayName = "Test",
            PasswordHash = "not-a-real-hash", Origin = DataOrigin.Demo, CreatedAt = DateTimeOffset.UtcNow
        };
        await using (var db = fixture.CreateDbContext())
        {
            db.Users.Add(user);
            db.DetectionSettings.Add(new DetectionSettings
            {
                ProjectId = projectId, Enabled = true, Threshold = 25, UpdatedAt = DateTimeOffset.UtcNow, UpdatedBy = user.Id
            });
            await db.SaveChangesAsync();
        }

        await using (var db = fixture.CreateDbContext())
            Assert.Equal(1, await db.Users.Where(u => u.Id == user.Id).ExecuteDeleteAsync());

        await using var check = fixture.CreateDbContext();
        var settings = await check.DetectionSettings.SingleAsync(s => s.ProjectId == projectId);
        Assert.Null(settings.UpdatedBy);
        Assert.True(settings.Enabled);
        Assert.Equal(25, settings.Threshold);
    }

    [Fact]
    public async Task Detection_settings_cannot_name_a_user_that_does_not_exist()
    {
        _ = fixture.CreateClient();
        var projectId = await SeedProjectAsync();
        await using var db = fixture.CreateDbContext();
        db.DetectionSettings.Add(new DetectionSettings { ProjectId = projectId, UpdatedAt = DateTimeOffset.UtcNow, UpdatedBy = Guid.NewGuid() });
        var ex = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, Assert.IsType<PostgresException>(ex.InnerException).SqlState);
    }

    /// <summary>Settings, state, one log record, an auto incident, a detection record and its link row.</summary>
    private async Task<(Guid RecordId, Guid LogId)> SeedDetectionDataAsync(Guid projectId)
    {
        await using var db = fixture.CreateDbContext();
        var now = DateTimeOffset.UtcNow;
        var log = new LogRecord
        {
            Id = Guid.NewGuid(), ProjectId = projectId, Source = "app.jsonl", LoggedAt = WindowStart.AddMinutes(1),
            Level = LogSeverity.Error, Service = "checkout", Message = "timeout after 5000ms", Origin = DataOrigin.Demo, IngestedAt = now
        };
        var incident = NewAutoIncident(projectId, "auto:logs:" + Guid.NewGuid().ToString("N"));
        var record = NewDetectionRecord(projectId, "checkout", "timeout after <n>ms", WindowStart);
        record.IncidentId = incident.Id;
        db.DetectionSettings.Add(new DetectionSettings { ProjectId = projectId, Enabled = true, UpdatedAt = now });
        db.DetectorStates.Add(new DetectorState { ProjectId = projectId, NextRunAt = now });
        db.LogRecords.Add(log);
        db.Incidents.Add(incident);
        db.DetectionRecords.Add(record);
        db.DetectionRecordLogs.Add(new DetectionRecordLog { DetectionRecordId = record.Id, LogRecordId = log.Id });
        await db.SaveChangesAsync();
        return (record.Id, log.Id);
    }

    private async Task<Guid> SeedProjectAsync()
    {
        await using var db = fixture.CreateDbContext();
        var project = new Project { Id = Guid.NewGuid(), Name = "detection test project", CreatedAt = DateTimeOffset.UtcNow, Origin = DataOrigin.Demo };
        db.Projects.Add(project);
        await db.SaveChangesAsync();
        return project.Id;
    }

    private static Incident NewAutoIncident(Guid projectId, string key) => new()
    {
        Id = Guid.NewGuid(), ProjectId = projectId, Title = "checkout: timeout after <n>ms", Description = "test",
        Severity = IncidentSeverity.High, Source = "auto:logs", Origin = DataOrigin.Demo,
        CreatedAt = DateTimeOffset.UtcNow, IdempotencyKey = key
    };

    private static DetectionRecord NewDetectionRecord(Guid projectId, string service, string pattern, DateTimeOffset windowStart) => new()
    {
        Id = Guid.NewGuid(), ProjectId = projectId, Service = service, MessagePattern = pattern,
        WindowStart = windowStart, WindowEnd = windowStart.AddMinutes(5), WindowMinutes = 5, Threshold = 10,
        RecordCount = 12, HighestLevel = LogSeverity.Error, FirstLoggedAt = windowStart, LastLoggedAt = windowStart.AddMinutes(4),
        Outcome = LogDetectionOutcome.NotOpenedLimit, Origin = DataOrigin.Demo, CreatedAt = DateTimeOffset.UtcNow
    };
}
