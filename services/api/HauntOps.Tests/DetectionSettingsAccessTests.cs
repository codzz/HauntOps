using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using HauntOps.Domain;
using Microsoft.EntityFrameworkCore;

namespace HauntOps.Tests;

/// <summary>
/// Log detection settings are owner-only and project-scoped (.kiro/specs/auto-incidents-from-logs, design Property 2).
/// Random data is seeded (new Random(seed)); every failure message names its seed.
/// </summary>
[Collection("postgres")]
public class DetectionSettingsAccessTests(PostgresFixture fixture)
{
    private static readonly string[] Levels = ["warn", "error", "fatal"];
    private static readonly string[] BodyKinds = ["valid", "out-of-range", "unknown-field", "not-json"];

    public static TheoryData<int> Seeds() => [11, 23, 47, 83, 131];

    /// <summary>
    /// Property 2: Settings are owner-only and project-scoped.
    /// For any caller and project, a non-member gets 404 on every detection endpoint, the same answer as for an
    /// unknown project id; a member who is not an owner gets 403 from PUT with the stored settings unchanged and
    /// can still read them; an owner's valid PUT succeeds.
    /// **Validates: Requirements 1.5, 1.6, 14.1**
    /// </summary>
    [Theory]
    [MemberData(nameof(Seeds))]
    public async Task Settings_are_owner_only_and_project_scoped(int seed)
    {
        var rng = new Random(seed);
        var why = $"seed {seed}";
        var (owner, _) = await fixture.CreateSignedInClientAsync();
        var (member, memberId) = await fixture.CreateSignedInClientAsync();
        var (outsider, _) = await fixture.CreateSignedInClientAsync();
        var projectId = await ProjectAsync(owner, $"Detection access {seed}");
        await AddMemberAsync(projectId, memberId, ProjectRole.Member);

        // Half the cases start from a stored row, the rest from the defaults (no row).
        if (rng.Next(2) == 0)
        {
            var initial = await PutAsync(owner, projectId, ValidBody(rng));
            Assert.True(initial.StatusCode == HttpStatusCode.OK, $"{why}: owner's initial PUT returned {(int)initial.StatusCode}");
        }
        var before = await SnapshotAsync(projectId);
        var auditBefore = await AuditCountAsync(projectId);
        var stateBefore = await StateExistsAsync(projectId);

        var unknownProjectId = Guid.NewGuid();
        for (var round = 0; round < 4; round++)
        {
            var kind = BodyKinds[rng.Next(BodyKinds.Length)];
            var body = Body(rng, kind);
            var at = $"{why}, round {round}, body {kind}";

            // Non-member: 404 everywhere, identical to an unknown project id (access is checked before the body).
            var unknown = await AllEndpointsAsync(outsider, unknownProjectId, body);
            var foreign = await AllEndpointsAsync(outsider, projectId, body);
            for (var i = 0; i < foreign.Length; i++)
            {
                Assert.True(foreign[i].Status == HttpStatusCode.NotFound, $"{at}: non-member {foreign[i].Name} returned {(int)foreign[i].Status}");
                Assert.True(unknown[i].Status == HttpStatusCode.NotFound, $"{at}: unknown project {unknown[i].Name} returned {(int)unknown[i].Status}");
                Assert.True(foreign[i].Body == unknown[i].Body, $"{at}: non-member {foreign[i].Name} body differs from the unknown-project body");
            }

            // Member (not owner): PUT is refused with 403 whatever the body; GET still reads the stored settings.
            var memberPut = await PutAsync(member, projectId, body);
            Assert.True(memberPut.StatusCode == HttpStatusCode.Forbidden, $"{at}: member PUT returned {(int)memberPut.StatusCode}");

            var memberGet = await member.GetAsync($"/api/v1/projects/{projectId}/detection/settings");
            Assert.True(memberGet.StatusCode == HttpStatusCode.OK, $"{at}: member GET /settings returned {(int)memberGet.StatusCode}");
            var shown = (await memberGet.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("settings");
            AssertShows(before, shown, at);
            var memberStatus = await member.GetAsync($"/api/v1/projects/{projectId}/detection/status");
            Assert.True(memberStatus.StatusCode == HttpStatusCode.OK, $"{at}: member GET /status returned {(int)memberStatus.StatusCode}");

            // Nothing the refused callers sent changed the stored row, wrote an audit entry or created detector state.
            Assert.True(await SnapshotAsync(projectId) == before, $"{at}: stored settings changed after refused requests");
            Assert.True(await AuditCountAsync(projectId) == auditBefore, $"{at}: a refused request wrote an audit entry");
            Assert.True(await StateExistsAsync(projectId) == stateBefore, $"{at}: a refused request changed detector state");
        }

        // Owner: a valid PUT succeeds and members then read the new values.
        var next = ValidBody(rng);
        var ownerPut = await PutAsync(owner, projectId, next);
        Assert.True(ownerPut.StatusCode == HttpStatusCode.OK, $"{why}: owner PUT returned {(int)ownerPut.StatusCode}");
        var ownerGet = await owner.GetAsync($"/api/v1/projects/{projectId}/detection/settings");
        Assert.True(ownerGet.StatusCode == HttpStatusCode.OK, $"{why}: owner GET /settings returned {(int)ownerGet.StatusCode}");
        var stored = await SnapshotAsync(projectId);
        Assert.NotNull(stored);
        var expected = JsonDocument.Parse(next).RootElement;
        Assert.True(stored!.Enabled == expected.GetProperty("enabled").GetBoolean()
            && stored.Threshold == expected.GetProperty("threshold").GetInt32()
            && stored.WindowMinutes == expected.GetProperty("windowMinutes").GetInt32()
            && stored.LookBackHours == expected.GetProperty("lookBackHours").GetInt32()
            && stored.CooldownMinutes == expected.GetProperty("cooldownMinutes").GetInt32()
            && LevelName(stored.MinimumLevel) == expected.GetProperty("minimumLevel").GetString(),
            $"{why}: stored settings {stored} do not match the owner's PUT {next}");
        var memberAfter = (await member.GetFromJsonAsync<JsonElement>($"/api/v1/projects/{projectId}/detection/settings")).GetProperty("settings");
        AssertShows(stored, memberAfter, why + ", after owner PUT");
    }

    // ---------------------------------------------------------------- helpers (private copies, test-only data)

    private sealed record Snapshot(bool Enabled, LogSeverity MinimumLevel, int Threshold, int WindowMinutes, int LookBackHours,
        int CooldownMinutes, DateTimeOffset UpdatedAt, Guid? UpdatedBy);

    private sealed record Answer(string Name, HttpStatusCode Status, string Body);

    private static async Task<Answer[]> AllEndpointsAsync(HttpClient client, Guid projectId, string body)
    {
        var getSettings = await client.GetAsync($"/api/v1/projects/{projectId}/detection/settings");
        var putSettings = await PutAsync(client, projectId, body);
        var getStatus = await client.GetAsync($"/api/v1/projects/{projectId}/detection/status");
        return
        [
            new("GET /settings", getSettings.StatusCode, await getSettings.Content.ReadAsStringAsync()),
            new("PUT /settings", putSettings.StatusCode, await putSettings.Content.ReadAsStringAsync()),
            new("GET /status", getStatus.StatusCode, await getStatus.Content.ReadAsStringAsync()),
        ];
    }

    private static Task<HttpResponseMessage> PutAsync(HttpClient client, Guid projectId, string body) =>
        client.PutAsync($"/api/v1/projects/{projectId}/detection/settings", new StringContent(body, Encoding.UTF8, "application/json"));

    private static string ValidBody(Random rng) => JsonSerializer.Serialize(new
    {
        enabled = rng.Next(2) == 0,
        minimumLevel = Levels[rng.Next(Levels.Length)],
        threshold = rng.Next(2, 10001),
        windowMinutes = rng.Next(1, 61),
        lookBackHours = rng.Next(0, 169),
        cooldownMinutes = rng.Next(0, 1441),
    });

    /// <summary>A body of the given kind. Refused callers must get the same answer whether or not the body is valid.</summary>
    private static string Body(Random rng, string kind)
    {
        switch (kind)
        {
            case "valid":
                return ValidBody(rng);
            case "out-of-range":
                return JsonSerializer.Serialize(new
                {
                    enabled = true,
                    minimumLevel = rng.Next(2) == 0 ? "info" : "error",
                    threshold = rng.Next(2) == 0 ? 1 : 10001,
                    windowMinutes = rng.Next(2) == 0 ? 0 : 61,
                    lookBackHours = 24,
                    cooldownMinutes = rng.Next(2) == 0 ? -1 : 1441,
                });
            case "unknown-field":
                var fields = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(ValidBody(rng))!;
                fields[$"extra{rng.Next(1000)}"] = JsonSerializer.SerializeToElement("x");
                return JsonSerializer.Serialize(fields);
            default:
                return "{not json";
        }
    }

    private static void AssertShows(Snapshot? stored, JsonElement shown, string at)
    {
        // An absent row reads as the defaults: off, error, 10, 5, 24, 30.
        var expected = stored ?? new Snapshot(false, LogSeverity.Error, 10, 5, 24, 30, default, null);
        Assert.True(shown.GetProperty("enabled").GetBoolean() == expected.Enabled
            && shown.GetProperty("minimumLevel").GetString() == LevelName(expected.MinimumLevel)
            && shown.GetProperty("threshold").GetInt32() == expected.Threshold
            && shown.GetProperty("windowMinutes").GetInt32() == expected.WindowMinutes
            && shown.GetProperty("lookBackHours").GetInt32() == expected.LookBackHours
            && shown.GetProperty("cooldownMinutes").GetInt32() == expected.CooldownMinutes,
            $"{at}: GET /settings showed {shown} but the stored settings are {expected}");
    }

    private static string LevelName(LogSeverity level) => level switch
    {
        LogSeverity.Warn => "warn",
        LogSeverity.Error => "error",
        LogSeverity.Fatal => "fatal",
        _ => level.ToString().ToLowerInvariant(),
    };

    private static async Task<Guid> ProjectAsync(HttpClient owner, string name)
    {
        var response = await owner.PostAsJsonAsync("/api/v1/projects", new { name });
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
    }

    private async Task AddMemberAsync(Guid projectId, Guid userId, ProjectRole role)
    {
        await using var db = fixture.CreateDbContext();
        db.ProjectMembers.Add(new ProjectMember { ProjectId = projectId, UserId = userId, Role = role });
        await db.SaveChangesAsync();
    }

    private async Task<Snapshot?> SnapshotAsync(Guid projectId)
    {
        await using var db = fixture.CreateDbContext();
        return await db.DetectionSettings.AsNoTracking().Where(s => s.ProjectId == projectId)
            .Select(s => new Snapshot(s.Enabled, s.MinimumLevel, s.Threshold, s.WindowMinutes, s.LookBackHours, s.CooldownMinutes, s.UpdatedAt, s.UpdatedBy))
            .FirstOrDefaultAsync();
    }

    private async Task<int> AuditCountAsync(Guid projectId)
    {
        await using var db = fixture.CreateDbContext();
        return await db.AuditEvents.CountAsync(a => a.ProjectId == projectId && a.Action == "detection.settings_updated");
    }

    private async Task<bool> StateExistsAsync(Guid projectId)
    {
        await using var db = fixture.CreateDbContext();
        return await db.DetectorStates.AnyAsync(s => s.ProjectId == projectId);
    }
}
