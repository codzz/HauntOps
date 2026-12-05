using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using HauntOps.Domain;
using Microsoft.EntityFrameworkCore;

namespace HauntOps.Tests;

/// <summary>
/// Property 1: Settings validation accepts exactly the in-range inputs.
/// For any submitted body, PUT /api/v1/projects/{id}/detection/settings stores it and returns 200 if and only if every
/// field is present and in range and no unknown field is present; otherwise it returns 400 naming exactly the failing
/// fields and leaves the stored row unchanged. A body over 4 KB is refused with 413 and changes nothing.
/// Tested over HTTP because the parser is internal. Random data is seeded (new Random(seed)); failures name the seed.
/// **Validates: Requirements 1.3, 1.4, 14.6**
/// </summary>
[Collection("postgres")]
public class DetectionSettingsValidationTests(PostgresFixture fixture)
{
    private const int MaxBodyBytes = 4 * 1024;
    private const int IterationsPerSeed = 25;
    private static readonly string[] Levels = ["warn", "error", "fatal"];
    private static readonly HashSet<string> KnownFields =
        ["enabled", "minimumLevel", "threshold", "windowMinutes", "lookBackHours", "cooldownMinutes"];

    /// <summary>Inclusive ranges of the integer fields, as stated in Requirement 1.3.</summary>
    private static readonly (string Name, int Min, int Max)[] IntFields =
    [
        ("threshold", 2, 10000),
        ("windowMinutes", 1, 60),
        ("lookBackHours", 0, 168),
        ("cooldownMinutes", 0, 1440),
    ];

    /// <summary>Unknown names, including case and spelling variants of real fields (matching is ordinal).</summary>
    private static readonly string[] UnknownNames =
        ["Threshold", "ENABLED", "minimum_level", "look_back_hours", "window", "cooldown", "projectId", "updatedBy", "extra", "$type"];

    [Theory]
    [InlineData(1)]
    [InlineData(17)]
    [InlineData(4242)]
    [InlineData(90210)]
    public async Task Put_accepts_exactly_the_in_range_bodies_and_names_every_failing_field(int seed)
    {
        var rng = new Random(seed);
        var (client, ownerId) = await fixture.CreateSignedInClientAsync();
        var projectId = await OwnedProjectWithSettingsAsync(ownerId, rng);

        for (var i = 0; i < IterationsPerSeed; i++)
        {
            var context = $"seed {seed}, iteration {i}";
            var (body, expectedFailures, valid) = GenerateBody(rng);
            var before = await SnapshotAsync(projectId);

            using var response = await PutAsync(client, projectId, body.ToJsonString());

            if (expectedFailures.Count == 0)
            {
                Assert.True(response.StatusCode == HttpStatusCode.OK,
                    $"{context}: expected 200 for {body.ToJsonString()}, got {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
                var settings = (await ReadJsonAsync(response)).GetProperty("settings");
                Assert.Equal(valid.Enabled, settings.GetProperty("enabled").GetBoolean());
                Assert.Equal(valid.Level, settings.GetProperty("minimumLevel").GetString());
                Assert.Equal(valid.Threshold, settings.GetProperty("threshold").GetInt32());
                Assert.Equal(valid.Window, settings.GetProperty("windowMinutes").GetInt32());
                Assert.Equal(valid.LookBack, settings.GetProperty("lookBackHours").GetInt32());
                Assert.Equal(valid.Cooldown, settings.GetProperty("cooldownMinutes").GetInt32());

                var after = await SnapshotAsync(projectId);
                Assert.NotNull(after);
                Assert.Equal((valid.Enabled, valid.Level, valid.Threshold, valid.Window, valid.LookBack, valid.Cooldown),
                    (after!.Enabled, LevelName(after.MinimumLevel), after.Threshold, after.WindowMinutes, after.LookBackHours, after.CooldownMinutes));
            }
            else
            {
                Assert.True(response.StatusCode == HttpStatusCode.BadRequest,
                    $"{context}: expected 400 for {body.ToJsonString()}, got {(int)response.StatusCode}");
                var errors = (await ReadJsonAsync(response)).GetProperty("errors");
                var named = errors.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal).ToArray();
                Assert.True(expectedFailures.Order(StringComparer.Ordinal).SequenceEqual(named),
                    $"{context}: expected failing fields [{string.Join(", ", expectedFailures.Order(StringComparer.Ordinal))}], " +
                    $"got [{string.Join(", ", named)}] for {body.ToJsonString()}");
                Assert.Equal(before, await SnapshotAsync(projectId));
            }
        }
    }

    [Theory]
    [InlineData(3)]
    [InlineData(808)]
    public async Task Put_refuses_a_body_over_4_KB_and_accepts_one_of_exactly_4_KB(int seed)
    {
        var rng = new Random(seed);
        var (client, ownerId) = await fixture.CreateSignedInClientAsync();
        var projectId = await OwnedProjectWithSettingsAsync(ownerId, rng);

        // A valid body padded with whitespace, so size is the only reason to refuse it.
        var (body, _, _) = GenerateBody(rng, forceValid: true);
        var json = body.ToJsonString();
        var before = await SnapshotAsync(projectId);

        using (var over = await PutAsync(client, projectId, Pad(json, MaxBodyBytes + 1 + rng.Next(0, 4096))))
            Assert.True(over.StatusCode == HttpStatusCode.RequestEntityTooLarge, $"seed {seed}: expected 413, got {(int)over.StatusCode}");
        Assert.Equal(before, await SnapshotAsync(projectId));

        using (var atLimit = await PutAsync(client, projectId, Pad(json, MaxBodyBytes)))
            Assert.True(atLimit.StatusCode == HttpStatusCode.OK, $"seed {seed}: expected 200 at exactly {MaxBodyBytes} bytes, got {(int)atLimit.StatusCode}");
    }

    private sealed record ValidSettings(bool Enabled, string Level, int Threshold, int Window, int LookBack, int Cooldown);

    /// <summary>Stored row as a comparable value; null while the project has no row.</summary>
    private sealed record Snapshot(bool Enabled, LogSeverity MinimumLevel, int Threshold, int WindowMinutes, int LookBackHours,
        int CooldownMinutes, DateTimeOffset UpdatedAt, Guid? UpdatedBy);

    /// <summary>
    /// Builds a body field by field. Each field is in range, on a boundary, just outside it, far outside it, of the wrong
    /// JSON type or missing; unknown fields are added at random. Returns the names that must fail and, when none fail,
    /// the values that must be stored.
    /// </summary>
    private static (JsonObject Body, HashSet<string> Failures, ValidSettings Valid) GenerateBody(Random rng, bool forceValid = false)
    {
        var body = new JsonObject();
        var failures = new HashSet<string>(StringComparer.Ordinal);
        // Mostly valid fields, so a good share of bodies are fully valid and the 200 branch is exercised.
        bool Valid() => forceValid || rng.NextDouble() < 0.8;

        var enabled = rng.Next(2) == 0;
        if (Valid()) body["enabled"] = enabled;
        else
        {
            failures.Add("enabled");
            switch (rng.Next(5))
            {
                case 0: break; // missing
                case 1: body["enabled"] = null; break;
                case 2: body["enabled"] = enabled ? "true" : "false"; break;
                case 3: body["enabled"] = rng.Next(2); break;
                default: body["enabled"] = new JsonArray(); break;
            }
        }

        var level = Levels[rng.Next(Levels.Length)];
        if (Valid()) body["minimumLevel"] = level;
        else
        {
            failures.Add("minimumLevel");
            JsonNode? bad = rng.Next(7) switch
            {
                0 => "info",
                1 => "Error",
                2 => "",
                3 => " warn",
                4 => 4,
                5 => null,
                _ => new JsonObject(),
            };
            if (rng.Next(6) != 0) body["minimumLevel"] = bad; // otherwise missing
        }

        var ints = new int[IntFields.Length];
        for (var f = 0; f < IntFields.Length; f++)
        {
            var (name, min, max) = IntFields[f];
            if (Valid())
            {
                ints[f] = rng.Next(4) switch { 0 => min, 1 => max, _ => rng.Next(min, max + 1) };
                body[name] = ints[f];
                continue;
            }
            failures.Add(name);
            switch (rng.Next(8))
            {
                case 0: body[name] = min - 1; break;
                case 1: body[name] = max + 1; break;
                case 2: body[name] = rng.Next(int.MinValue, min - 1); break;
                case 3: body[name] = (long)int.MaxValue + 1 + rng.Next(1000); break; // not an Int32
                case 4: body[name] = min + 0.5; break; // fractional
                case 5: body[name] = rng.Next(min, max + 1).ToString(System.Globalization.CultureInfo.InvariantCulture); break; // string
                case 6: body[name] = null; break;
                default: break; // missing
            }
        }

        if (!forceValid && rng.NextDouble() < 0.3)
        {
            foreach (var name in UnknownNames.OrderBy(_ => rng.Next()).Take(rng.Next(1, 4)))
            {
                Assert.DoesNotContain(name, KnownFields);
                body[name] = rng.Next(3) switch { 0 => (JsonNode?)rng.Next(), 1 => "x", _ => null };
                failures.Add(name);
            }
        }

        return (body, failures, new ValidSettings(enabled, level, ints[0], ints[1], ints[2], ints[3]));
    }

    /// <summary>Appends spaces after the JSON value so the UTF-8 body is exactly <paramref name="bytes"/> long.</summary>
    private static string Pad(string json, int bytes)
    {
        var length = Encoding.UTF8.GetByteCount(json);
        Assert.True(length <= bytes, $"body of {length} bytes does not fit in {bytes}");
        return json + new string(' ', bytes - length);
    }

    private static Task<HttpResponseMessage> PutAsync(HttpClient client, Guid projectId, string json) =>
        client.PutAsync($"/api/v1/projects/{projectId}/detection/settings", new StringContent(json, Encoding.UTF8, "application/json"));

    private static async Task<JsonElement> ReadJsonAsync(HttpResponseMessage response)
    {
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return doc.RootElement.Clone();
    }

    private static string LevelName(LogSeverity level) => level switch
    {
        LogSeverity.Warn => "warn",
        LogSeverity.Error => "error",
        LogSeverity.Fatal => "fatal",
        _ => level.ToString(),
    };

    private async Task<Snapshot?> SnapshotAsync(Guid projectId)
    {
        await using var db = fixture.CreateDbContext();
        var s = await db.DetectionSettings.AsNoTracking().FirstOrDefaultAsync(x => x.ProjectId == projectId);
        return s is null ? null
            : new Snapshot(s.Enabled, s.MinimumLevel, s.Threshold, s.WindowMinutes, s.LookBackHours, s.CooldownMinutes, s.UpdatedAt, s.UpdatedBy);
    }

    /// <summary>A project owned by <paramref name="ownerId"/> with a stored, randomly chosen valid settings row.</summary>
    private async Task<Guid> OwnedProjectWithSettingsAsync(Guid ownerId, Random rng)
    {
        await using var db = fixture.CreateDbContext();
        var project = new Project { Id = Guid.NewGuid(), Name = $"detection validation {rng.Next()}", Origin = DataOrigin.Demo, CreatedAt = DateTimeOffset.UtcNow };
        db.Projects.Add(project);
        db.ProjectMembers.Add(new ProjectMember { ProjectId = project.Id, UserId = ownerId, Role = ProjectRole.Owner });
        db.DetectionSettings.Add(new DetectionSettings
        {
            ProjectId = project.Id,
            Enabled = false,
            MinimumLevel = new[] { LogSeverity.Warn, LogSeverity.Error, LogSeverity.Fatal }[rng.Next(3)],
            Threshold = rng.Next(2, 10001),
            WindowMinutes = rng.Next(1, 61),
            LookBackHours = rng.Next(0, 169),
            CooldownMinutes = rng.Next(0, 1441),
            UpdatedAt = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero),
        });
        await db.SaveChangesAsync();
        return project.Id;
    }
}
