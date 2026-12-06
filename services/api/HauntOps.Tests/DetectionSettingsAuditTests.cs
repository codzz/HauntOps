using System.Net.Http.Json;
using System.Text.Json;
using HauntOps.Api.Detection;
using HauntOps.Domain;
using Microsoft.EntityFrameworkCore;

namespace HauntOps.Tests;

/// <summary>
/// Property 3 of .kiro/specs/auto-incidents-from-logs: a settings change writes exactly the matching audit diff in
/// one transaction. For seeded pairs of valid stored and submitted settings, the one "detection.settings_updated"
/// entry names exactly the differing fields with their old and new values; an identical save writes nothing; and a
/// forced audit failure leaves the settings unchanged.
/// Random data is seeded (new Random(seed)); every failure message names its seed and case.
/// **Validates: Requirements 2.1, 2.2, 2.3**
/// </summary>
[Collection("postgres")]
public class DetectionSettingsAuditTests(PostgresFixture fixture)
{
    private const string AuditAction = "detection.settings_updated";
    private const int CasesPerSeed = 12;
    private static readonly string[] LevelNames = ["warn", "error", "fatal"];
    private static readonly Dictionary<string, LogSeverity> Levels = new()
    {
        ["warn"] = LogSeverity.Warn, ["error"] = LogSeverity.Error, ["fatal"] = LogSeverity.Fatal
    };
    private static readonly string[] FieldNames = ["enabled", "minimumLevel", "threshold", "windowMinutes", "lookBackHours", "cooldownMinutes"];

    /// <summary>The documented defaults of a project with no stored row.</summary>
    private static readonly Settings Defaults = new(false, "error", 10, 5, 24, 30);

    public static TheoryData<int> Seeds() => [11, 23, 47, 101, 211];

    [Theory]
    [MemberData(nameof(Seeds))]
    public async Task A_save_writes_one_audit_entry_with_exactly_the_changed_fields_or_nothing_when_identical(int seed)
    {
        var rng = new Random(seed);
        var (owner, ownerId) = await fixture.CreateSignedInClientAsync();

        for (var n = 0; n < CasesPerSeed; n++)
        {
            var label = $"seed {seed}, case {n}";
            var projectId = await CreateProjectAsync(owner);
            var stored = rng.Next(4) == 0 ? null : RandomSettings(rng);
            if (stored is not null) await StoreAsync(projectId, stored, ownerId);
            var current = stored ?? Defaults;
            var (submitted, changed) = Mutate(rng, current);
            var before = await SnapshotAsync(projectId);

            var response = await owner.PutAsJsonAsync($"/api/v1/projects/{projectId}/detection/settings", Body(submitted));
            Check(response.IsSuccessStatusCode, $"{label}: PUT returned {(int)response.StatusCode} for {submitted}");

            var entries = await SettingsAuditAsync(owner, projectId);
            if (changed.Count == 0)
            {
                // Identical settings: no audit entry and no write at all (an absent row stays absent).
                Check(entries.Count == 0, $"{label}: identical save wrote {entries.Count} audit entries");
                Check(await SnapshotAsync(projectId) == before, $"{label}: identical save changed the stored settings");
                continue;
            }

            Check(entries.Count == 1, $"{label}: expected one audit entry, found {entries.Count}");
            var entry = entries[0];
            Check(entry.GetProperty("targetType").GetString() == "detection_settings", $"{label}: wrong target type");
            Check(entry.GetProperty("targetId").GetString() == projectId.ToString(), $"{label}: wrong target id");
            Check(entry.GetProperty("actorId").GetGuid() == ownerId, $"{label}: wrong actor");
            AssertDiff(label, entry.GetProperty("details").GetProperty("changes"), current, submitted, changed);

            // The new settings were committed with the entry.
            var after = await SnapshotAsync(projectId);
            Check(after?.Settings == submitted, $"{label}: stored {after?.Settings}, expected {submitted}");
            Check(after?.UpdatedBy == ownerId, $"{label}: updated_by is not the owner");

            // Saving the same settings again writes nothing more.
            var again = await owner.PutAsJsonAsync($"/api/v1/projects/{projectId}/detection/settings", Body(submitted));
            Check(again.IsSuccessStatusCode, $"{label}: repeat PUT returned {(int)again.StatusCode}");
            Check((await SettingsAuditAsync(owner, projectId)).Count == 1, $"{label}: repeating an identical save wrote another audit entry");
            Check(await SnapshotAsync(projectId) == after, $"{label}: repeating an identical save changed the stored row");
        }
    }

    [Theory]
    [MemberData(nameof(Seeds))]
    public async Task A_failed_audit_write_leaves_the_settings_unchanged(int seed)
    {
        var rng = new Random(seed);
        var (owner, ownerId) = await fixture.CreateSignedInClientAsync();
        var label = $"seed {seed}";
        var projectId = await CreateProjectAsync(owner);
        var stored = rng.Next(3) == 0 ? null : RandomSettings(rng);
        if (stored is not null) await StoreAsync(projectId, stored, ownerId);
        var current = stored ?? Defaults;
        Settings submitted;
        List<string> changed;
        do (submitted, changed) = Mutate(rng, current); while (changed.Count == 0);
        var before = await SnapshotAsync(projectId);

        // A deferred constraint trigger fails this project's settings audit insert at COMMIT, after the settings
        // statements have run in the same transaction. Scoped to this project id, removed in finally.
        var name = $"hauntops_test_fail_audit_{Guid.NewGuid():N}";
#pragma warning disable EF1002, EF1003 // DDL takes no parameters; the SQL holds only a fresh GUID and constants.
        await using (var db = fixture.CreateDbContext())
        {
            await db.Database.ExecuteSqlRawAsync(
                $"CREATE FUNCTION {name}() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RAISE EXCEPTION 'forced audit failure (test)'; END $$;");
            await db.Database.ExecuteSqlRawAsync(
                $"CREATE CONSTRAINT TRIGGER {name} AFTER INSERT ON audit_events DEFERRABLE INITIALLY DEFERRED FOR EACH ROW " +
                $"WHEN (NEW.project_id = '{projectId}'::uuid AND NEW.action = '{AuditAction}') EXECUTE FUNCTION {name}();");
        }
        try
        {
            HttpResponseMessage? response = null;
            try
            {
                response = await owner.PutAsJsonAsync($"/api/v1/projects/{projectId}/detection/settings", Body(submitted));
            }
            catch (Exception)
            {
                // The test server may surface the unhandled database error as an exception instead of a 500.
            }
            if (response is not null)
                Check(!response.IsSuccessStatusCode, $"{label}: PUT succeeded although the audit write failed ({(int)response.StatusCode})");
        }
        finally
        {
            await using var db = fixture.CreateDbContext();
            await db.Database.ExecuteSqlRawAsync($"DROP TRIGGER IF EXISTS {name} ON audit_events;");
            await db.Database.ExecuteSqlRawAsync($"DROP FUNCTION IF EXISTS {name}();");
        }
#pragma warning restore EF1002, EF1003

        Check(await SnapshotAsync(projectId) == before, $"{label}: settings changed although the audit write failed");
        Check((await SettingsAuditAsync(owner, projectId)).Count == 0, $"{label}: an audit entry was stored");
        await using (var check = fixture.CreateDbContext())
            Check(!await check.DetectorStates.AnyAsync(s => s.ProjectId == projectId), $"{label}: detector state was written");
    }

    // ---------------------------------------------------------------- helpers

    private sealed record Settings(bool Enabled, string Level, int Threshold, int WindowMinutes, int LookBackHours, int CooldownMinutes);

    private sealed record Snapshot(Settings Settings, DateTimeOffset UpdatedAt, Guid? UpdatedBy);

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Xunit.Sdk.XunitException(message);
    }

    private static object Body(Settings s) => new
    {
        enabled = s.Enabled, minimumLevel = s.Level, threshold = s.Threshold, windowMinutes = s.WindowMinutes,
        lookBackHours = s.LookBackHours, cooldownMinutes = s.CooldownMinutes
    };

    /// <summary>A valid setting value, biased towards the range boundaries.</summary>
    private static int Pick(Random rng, int min, int max) => rng.Next(4) switch
    {
        0 => min,
        1 => max,
        _ => rng.Next(min, max + 1)
    };

    private static int Other(Random rng, int current, int min, int max)
    {
        int value;
        do value = Pick(rng, min, max); while (value == current);
        return value;
    }

    private static Settings RandomSettings(Random rng) => new(
        rng.Next(2) == 0,
        LevelNames[rng.Next(LevelNames.Length)],
        Pick(rng, DetectionEndpoints.MinThreshold, DetectionEndpoints.MaxThreshold),
        Pick(rng, DetectionEndpoints.MinWindowMinutes, DetectionEndpoints.MaxWindowMinutes),
        Pick(rng, DetectionEndpoints.MinLookBackHours, DetectionEndpoints.MaxLookBackHours),
        Pick(rng, DetectionEndpoints.MinCooldownMinutes, DetectionEndpoints.MaxCooldownMinutes));

    /// <summary>Changes a random subset of fields (sometimes none) to a different valid value.</summary>
    private static (Settings Next, List<string> Changed) Mutate(Random rng, Settings s)
    {
        var changed = rng.Next(4) == 0 ? [] : FieldNames.Where(_ => rng.Next(2) == 0).ToList();
        var next = s;
        foreach (var field in changed)
        {
            next = field switch
            {
                "enabled" => next with { Enabled = !next.Enabled },
                "minimumLevel" => next with { Level = LevelNames.Where(l => l != next.Level).ElementAt(rng.Next(2)) },
                "threshold" => next with { Threshold = Other(rng, next.Threshold, DetectionEndpoints.MinThreshold, DetectionEndpoints.MaxThreshold) },
                "windowMinutes" => next with { WindowMinutes = Other(rng, next.WindowMinutes, DetectionEndpoints.MinWindowMinutes, DetectionEndpoints.MaxWindowMinutes) },
                "lookBackHours" => next with { LookBackHours = Other(rng, next.LookBackHours, DetectionEndpoints.MinLookBackHours, DetectionEndpoints.MaxLookBackHours) },
                "cooldownMinutes" => next with { CooldownMinutes = Other(rng, next.CooldownMinutes, DetectionEndpoints.MinCooldownMinutes, DetectionEndpoints.MaxCooldownMinutes) },
                _ => throw new InvalidOperationException(field)
            };
        }
        return (next, changed);
    }

    /// <summary>The changed-field map holds exactly the expected fields, each with its old and new value.</summary>
    private static void AssertDiff(string label, JsonElement changes, Settings before, Settings after, List<string> changed)
    {
        Check(changes.ValueKind == JsonValueKind.Object, $"{label}: details.changes is not an object");
        var keys = changes.EnumerateObject().Select(p => p.Name).Order().ToArray();
        var expected = changed.Order().ToArray();
        Check(keys.SequenceEqual(expected), $"{label}: changed fields [{string.Join(", ", keys)}], expected [{string.Join(", ", expected)}]");
        foreach (var field in changed)
        {
            var diff = changes.GetProperty(field);
            Check(diff.EnumerateObject().Select(p => p.Name).Order().SequenceEqual(["new", "old"]), $"{label}: {field} must hold exactly old and new");
            Check(Value(diff.GetProperty("old")) == Value(before, field), $"{label}: {field}.old is {diff.GetProperty("old")}, expected {Value(before, field)}");
            Check(Value(diff.GetProperty("new")) == Value(after, field), $"{label}: {field}.new is {diff.GetProperty("new")}, expected {Value(after, field)}");
        }
    }

    private static string Value(JsonElement e) => e.ValueKind switch
    {
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        JsonValueKind.Number => e.GetInt32().ToString(),
        JsonValueKind.String => "\"" + e.GetString() + "\"",
        _ => $"<{e.ValueKind}>"
    };

    private static string Value(Settings s, string field) => field switch
    {
        "enabled" => s.Enabled ? "true" : "false",
        "minimumLevel" => "\"" + s.Level + "\"",
        "threshold" => s.Threshold.ToString(),
        "windowMinutes" => s.WindowMinutes.ToString(),
        "lookBackHours" => s.LookBackHours.ToString(),
        "cooldownMinutes" => s.CooldownMinutes.ToString(),
        _ => throw new InvalidOperationException(field)
    };

    private static async Task<Guid> CreateProjectAsync(HttpClient client)
    {
        var response = await client.PostAsJsonAsync("/api/v1/projects", new { name = $"Detection audit project {Guid.NewGuid():N}" });
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private async Task StoreAsync(Guid projectId, Settings s, Guid updatedBy)
    {
        await using var db = fixture.CreateDbContext();
        db.DetectionSettings.Add(new DetectionSettings
        {
            ProjectId = projectId, Enabled = s.Enabled, MinimumLevel = Levels[s.Level], Threshold = s.Threshold,
            WindowMinutes = s.WindowMinutes, LookBackHours = s.LookBackHours, CooldownMinutes = s.CooldownMinutes,
            UpdatedAt = DateTimeOffset.UtcNow.AddDays(-1), UpdatedBy = updatedBy
        });
        await db.SaveChangesAsync();
    }

    /// <summary>The stored row as read back from the database, or null when the project has no row.</summary>
    private async Task<Snapshot?> SnapshotAsync(Guid projectId)
    {
        await using var db = fixture.CreateDbContext();
        var row = await db.DetectionSettings.AsNoTracking().FirstOrDefaultAsync(s => s.ProjectId == projectId);
        if (row is null) return null;
        var level = Levels.Single(l => l.Value == row.MinimumLevel).Key;
        return new Snapshot(new Settings(row.Enabled, level, row.Threshold, row.WindowMinutes, row.LookBackHours, row.CooldownMinutes),
            row.UpdatedAt, row.UpdatedBy);
    }

    /// <summary>The project's settings audit entries, read through the owner-only audit endpoint.</summary>
    private static async Task<List<JsonElement>> SettingsAuditAsync(HttpClient owner, Guid projectId)
    {
        var page = await owner.GetFromJsonAsync<JsonElement>($"/api/v1/projects/{projectId}/audit");
        return page.EnumerateArray().Where(e => e.GetProperty("action").GetString() == AuditAction).ToList();
    }
}
