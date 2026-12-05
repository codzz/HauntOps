using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using HauntOps.Domain;
using Microsoft.EntityFrameworkCore;

namespace HauntOps.Tests;

/// <summary>
/// Cross-project isolation of the log detection endpoints (.kiro/specs/auto-incidents-from-logs, task 3.7).
/// Property 18: Matching-log reads are project-scoped (API half).
/// A user outside a project gets 404 from every detection endpoint, the same answer as for an id that does not exist;
/// members get their own data; totals and bodies never include another project's rows, even when rows in the
/// database point across projects.
/// **Validates: Requirements 12.3, 14.1, 14.2**
/// </summary>
[Collection("postgres")]
public class DetectionIsolationTests(PostgresFixture fixture)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    private static readonly object ValidSettings = new
    {
        enabled = true, minimumLevel = "warn", threshold = 99, windowMinutes = 7, lookBackHours = 1, cooldownMinutes = 5
    };

    [Fact]
    public async Task Settings_and_status_of_another_users_project_answer_404_and_put_changes_nothing()
    {
        var w = await SeedAsync(aliceLogsPerRecord: [3, 2]);
        var problems = new List<string>();

        var bobUrls = new[] { $"/api/v1/projects/{w.BobProject}/detection/settings", $"/api/v1/projects/{w.BobProject}/detection/status" };
        var unknown = Guid.NewGuid();
        foreach (var url in bobUrls)
        {
            Check(problems, (await w.Alice.GetAsync(url)).StatusCode == HttpStatusCode.NotFound, $"alice GET {url}: expected 404");
            var missing = url.Replace(w.BobProject.ToString(), unknown.ToString());
            Check(problems, (await w.Alice.GetAsync(missing)).StatusCode == HttpStatusCode.NotFound, $"alice GET {missing}: expected 404");
        }

        // A valid body, so only the access check can refuse it; an invalid one must not reveal the project through a 400.
        var put = await w.Alice.PutAsJsonAsync($"/api/v1/projects/{w.BobProject}/detection/settings", ValidSettings);
        Check(problems, put.StatusCode == HttpStatusCode.NotFound, $"alice PUT Bob's settings: HTTP {(int)put.StatusCode}, expected 404");
        var badPut = await w.Alice.PutAsJsonAsync($"/api/v1/projects/{w.BobProject}/detection/settings", new { threshold = -1, extra = 1 });
        Check(problems, badPut.StatusCode == HttpStatusCode.NotFound, $"alice PUT invalid body to Bob's settings: HTTP {(int)badPut.StatusCode}, expected 404");
        var putUnknown = await w.Alice.PutAsJsonAsync($"/api/v1/projects/{unknown}/detection/settings", ValidSettings);
        Check(problems, putUnknown.StatusCode == HttpStatusCode.NotFound, $"alice PUT unknown project: HTTP {(int)putUnknown.StatusCode}, expected 404");
        foreach (var r in new[] { put, badPut })
            Check(problems, !(await r.Content.ReadAsStringAsync()).Contains(w.BobMarker), "a 404 body named Bob's data");

        // Bob's settings, state and audit trail are untouched by Alice's PUT.
        await using (var db = fixture.CreateDbContext())
        {
            var settings = await db.DetectionSettings.AsNoTracking().SingleAsync(s => s.ProjectId == w.BobProject);
            Check(problems, !settings.Enabled && settings.Threshold == 37 && settings.MinimumLevel == LogSeverity.Error && settings.UpdatedBy == w.BobId,
                "Bob's settings row changed after Alice's PUT");
            var state = await db.DetectorStates.AsNoTracking().SingleAsync(s => s.ProjectId == w.BobProject);
            Check(problems, !state.LookBackDue && state.LookBackUntil is null, "Bob's detector state was set up for a look-back by Alice's PUT");
            Check(problems, !await db.AuditEvents.AnyAsync(a => a.ProjectId == w.BobProject && a.Action == "detection.settings_updated"),
                "Alice's PUT left an audit entry in Bob's project");
        }

        // Members of B (owner Bob, member Carol) read B's data.
        foreach (var (who, client) in new[] { ("bob", w.Bob), ("carol", w.Carol) })
        {
            var settings = await client.GetAsync(bobUrls[0]);
            Check(problems, settings.StatusCode == HttpStatusCode.OK, $"{who} GET Bob's settings: HTTP {(int)settings.StatusCode}");
            if (settings.IsSuccessStatusCode)
            {
                var body = await settings.Content.ReadFromJsonAsync<JsonElement>(Json);
                Check(problems, body.GetProperty("settings").GetProperty("threshold").GetInt32() == 37, $"{who}: Bob's threshold not returned");
                Check(problems, body.GetProperty("status").GetProperty("lastError").GetString() == $"bob error {w.BobMarker}",
                    $"{who}: Bob's detector status not returned");
            }
            var status = await client.GetAsync(bobUrls[1]);
            Check(problems, status.StatusCode == HttpStatusCode.OK, $"{who} GET Bob's status: HTTP {(int)status.StatusCode}");
            if (status.IsSuccessStatusCode)
                Check(problems, (await status.Content.ReadFromJsonAsync<JsonElement>(Json)).GetProperty("recordsScannedTotal").GetInt64() == 3700,
                    $"{who}: Bob's scanned total not returned");
        }

        // Alice's own reads show her project's values and nothing of Bob's.
        var own = await w.Alice.GetAsync($"/api/v1/projects/{w.AliceProject}/detection/settings");
        Check(problems, own.StatusCode == HttpStatusCode.OK, $"alice GET own settings: HTTP {(int)own.StatusCode}");
        var ownText = await own.Content.ReadAsStringAsync();
        Check(problems, !ownText.Contains(w.BobMarker), "Alice's settings body holds Bob's detector status");
        if (own.IsSuccessStatusCode)
        {
            var body = JsonSerializer.Deserialize<JsonElement>(ownText, Json);
            Check(problems, body.GetProperty("settings").GetProperty("threshold").GetInt32() == 11, "Alice's threshold not returned");
            Check(problems, body.GetProperty("status").GetProperty("recordsScannedTotal").GetInt64() == 1100, "Alice's scanned total not returned");
        }

        // Bob, the owner of B, still changes his own settings; Carol, a Member, does not.
        var carolPut = await w.Carol.PutAsJsonAsync(bobUrls[0], ValidSettings);
        Check(problems, carolPut.StatusCode == HttpStatusCode.Forbidden, $"carol PUT Bob's settings: HTTP {(int)carolPut.StatusCode}, expected 403");
        var bobPut = await w.Bob.PutAsJsonAsync(bobUrls[0], ValidSettings);
        Check(problems, bobPut.StatusCode == HttpStatusCode.OK, $"bob PUT own settings: HTTP {(int)bobPut.StatusCode}");
        await using (var db = fixture.CreateDbContext())
            Check(problems, (await db.DetectionSettings.AsNoTracking().SingleAsync(s => s.ProjectId == w.AliceProject)).Threshold == 11,
                "Bob's PUT changed Alice's settings");

        Assert.True(problems.Count == 0, string.Join('\n', problems));
    }

    [Fact]
    public async Task Detection_reads_of_another_users_incident_or_detection_record_answer_404()
    {
        var w = await SeedAsync(aliceLogsPerRecord: [3, 2]);
        var problems = new List<string>();
        var unknown = Guid.NewGuid();

        async Task Expect404(HttpClient client, string who, string url)
        {
            var response = await client.GetAsync(url);
            Check(problems, response.StatusCode == HttpStatusCode.NotFound, $"{who} GET {url}: HTTP {(int)response.StatusCode}, expected 404");
            Check(problems, !response.Headers.Contains("X-Total-Count"), $"{who} GET {url}: a 404 carried X-Total-Count");
            var text = await response.Content.ReadAsStringAsync();
            Check(problems, !text.Contains(w.BobMarker) && !text.Contains(w.AliceMarker), $"{who} GET {url}: a 404 body held detection data");
        }

        // Another user's incident, with and without parameters; invalid paging still answers 404 (access is checked first).
        foreach (var url in new[]
        {
            $"/api/v1/incidents/{w.BobIncident}/detections",
            $"/api/v1/incidents/{w.BobIncident}/detections/logs",
            $"/api/v1/incidents/{w.BobIncident}/detections/logs?detectionRecordId={w.BobRecord}",
            $"/api/v1/incidents/{w.BobIncident}/detections/logs?skip=0&take=50",
            $"/api/v1/incidents/{w.BobIncident}/detections/logs?take=1000",
            $"/api/v1/incidents/{unknown}/detections",
            $"/api/v1/incidents/{unknown}/detections/logs",
        })
            await Expect404(w.Alice, "alice", url);

        // Alice's own incident with a detection record id from project B: Bob's record of Bob's incident, and a project B
        // record that points at Alice's incident. Both answer like a missing record.
        foreach (var recordId in new[] { w.BobRecord, w.StrayBobRecord, unknown })
            await Expect404(w.Alice, "alice", $"/api/v1/incidents/{w.AliceIncident}/detections/logs?detectionRecordId={recordId}");

        // The other direction: Bob cannot read Alice's incident, even with his own record id or Alice's.
        foreach (var url in new[]
        {
            $"/api/v1/incidents/{w.AliceIncident}/detections",
            $"/api/v1/incidents/{w.AliceIncident}/detections/logs",
            $"/api/v1/incidents/{w.AliceIncident}/detections/logs?detectionRecordId={w.AliceRecords[0]}",
            $"/api/v1/incidents/{w.AliceIncident}/detections/logs?detectionRecordId={w.StrayBobRecord}",
        })
            await Expect404(w.Bob, "bob", url);

        // Bob also cannot read Alice's record through his own incident.
        await Expect404(w.Bob, "bob", $"/api/v1/incidents/{w.BobIncident}/detections/logs?detectionRecordId={w.AliceRecords[0]}");

        // Members of B (owner and Member) get B's data.
        foreach (var (who, client) in new[] { ("bob", w.Bob), ("carol", w.Carol) })
        {
            var list = await client.GetAsync($"/api/v1/incidents/{w.BobIncident}/detections");
            Check(problems, list.StatusCode == HttpStatusCode.OK, $"{who} GET Bob's detections: HTTP {(int)list.StatusCode}");
            if (list.IsSuccessStatusCode)
            {
                Check(problems, Ids(await list.Content.ReadFromJsonAsync<JsonElement>(Json), "id").SequenceEqual([w.BobRecord]),
                    $"{who}: Bob's detections are not exactly Bob's record");
                Check(problems, TotalHeader(list) == 1, $"{who}: Bob's detections X-Total-Count {TotalHeader(list)}, expected 1");
            }
            var logs = await client.GetAsync($"/api/v1/incidents/{w.BobIncident}/detections/logs?detectionRecordId={w.BobRecord}");
            Check(problems, logs.StatusCode == HttpStatusCode.OK, $"{who} GET Bob's matching logs: HTTP {(int)logs.StatusCode}");
            if (logs.IsSuccessStatusCode)
            {
                Check(problems, Ids(await logs.Content.ReadFromJsonAsync<JsonElement>(Json), "id").ToHashSet().SetEquals(w.BobLogs),
                    $"{who}: Bob's matching logs are not exactly Bob's linked logs");
                Check(problems, TotalHeader(logs) == w.BobLogs.Count, $"{who}: Bob's logs X-Total-Count {TotalHeader(logs)}, expected {w.BobLogs.Count}");
            }
        }

        Assert.True(problems.Count == 0, string.Join('\n', problems));
    }

    [Fact]
    public async Task Matching_logs_page_over_120_linked_records_and_count_only_accessible_rows()
    {
        // 70 + 50 = 120 accessible links. The seed also links Alice's first record to one of Bob's log records, and puts a
        // project B detection record on Alice's incident: neither may be returned or counted.
        var w = await SeedAsync(aliceLogsPerRecord: [70, 50]);
        var problems = new List<string>();
        var foreignIds = w.BobLogs.Append(w.BobRecord).Append(w.StrayBobRecord).ToHashSet();
        var expectedOrder = w.AliceLogs.OrderBy(l => l.LoggedAt).Select(l => l.Id).ToList();

        // Detection records of Alice's incident.
        var detections = await w.Alice.GetAsync($"/api/v1/incidents/{w.AliceIncident}/detections");
        Check(problems, detections.StatusCode == HttpStatusCode.OK, $"GET detections: HTTP {(int)detections.StatusCode}");
        var detectionsText = await detections.Content.ReadAsStringAsync();
        Check(problems, TotalHeader(detections) == 2, $"GET detections: X-Total-Count {TotalHeader(detections)?.ToString() ?? "missing"}, expected 2");
        var detectionIds = Ids(JsonSerializer.Deserialize<JsonElement>(detectionsText, Json), "id");
        Check(problems, detectionIds.ToHashSet().SetEquals(w.AliceRecords) && detectionIds.Count == 2,
            $"GET detections: ids {string.Join(",", detectionIds)}, expected Alice's two records");
        Check(problems, !detectionsText.Contains(w.BobMarker), "GET detections: body holds a project B record");

        // Walk all matching logs in pages of 50: 50, 50, 20, each with the full total, in time order, no overlap or gap.
        var seen = new List<Guid>();
        var sizes = new List<int>();
        for (var skip = 0; skip < 150; skip += 50)
        {
            var url = $"/api/v1/incidents/{w.AliceIncident}/detections/logs?skip={skip}&take=50";
            var page = await w.Alice.GetAsync(url);
            Check(problems, page.StatusCode == HttpStatusCode.OK, $"GET {url}: HTTP {(int)page.StatusCode}");
            if (!page.IsSuccessStatusCode) continue;
            Check(problems, TotalHeader(page) == 120, $"GET {url}: X-Total-Count {TotalHeader(page)?.ToString() ?? "missing"}, expected 120");
            var text = await page.Content.ReadAsStringAsync();
            Check(problems, !text.Contains(w.BobMarker), $"GET {url}: body holds a project B log message");
            var ids = Ids(JsonSerializer.Deserialize<JsonElement>(text, Json), "id");
            Check(problems, !ids.Any(foreignIds.Contains), $"GET {url}: returned a project B id");
            sizes.Add(ids.Count);
            seen.AddRange(ids);
        }
        Check(problems, sizes.SequenceEqual([50, 50, 20]), $"page sizes {string.Join(",", sizes)}, expected 50,50,20");
        Check(problems, seen.SequenceEqual(expectedOrder), $"walk saw {seen.Count} logs ({seen.Distinct().Count()} distinct), expected Alice's 120 in time order");

        // The default page is 50; take above 50 is refused; a skip past the end is empty but keeps the total.
        var first = await w.Alice.GetAsync($"/api/v1/incidents/{w.AliceIncident}/detections/logs");
        if (first.IsSuccessStatusCode)
            Check(problems, Ids(await first.Content.ReadFromJsonAsync<JsonElement>(Json), "id").SequenceEqual(expectedOrder.Take(50)),
                "default request did not return the first 50 logs");
        else problems.Add($"default request: HTTP {(int)first.StatusCode}");
        var tooMany = await w.Alice.GetAsync($"/api/v1/incidents/{w.AliceIncident}/detections/logs?take=51");
        Check(problems, tooMany.StatusCode == HttpStatusCode.BadRequest, $"take=51: HTTP {(int)tooMany.StatusCode}, expected 400");
        var past = await w.Alice.GetAsync($"/api/v1/incidents/{w.AliceIncident}/detections/logs?skip=500&take=50");
        if (past.IsSuccessStatusCode)
        {
            Check(problems, TotalHeader(past) == 120, $"skip=500: X-Total-Count {TotalHeader(past)}, expected 120");
            Check(problems, Ids(await past.Content.ReadFromJsonAsync<JsonElement>(Json), "id").Count == 0, "skip=500: page was not empty");
        }
        else problems.Add($"skip=500: HTTP {(int)past.StatusCode}");

        // Filtered by one of Alice's records: only that record's logs; the cross-project link is not counted.
        foreach (var (recordId, logs) in new[] { (w.AliceRecords[0], w.AliceLogs.Take(70).ToList()), (w.AliceRecords[1], w.AliceLogs.Skip(70).ToList()) })
        {
            var recordSeen = new List<Guid>();
            for (var skip = 0; skip < logs.Count; skip += 50)
            {
                var url = $"/api/v1/incidents/{w.AliceIncident}/detections/logs?detectionRecordId={recordId}&skip={skip}&take=50";
                var page = await w.Alice.GetAsync(url);
                Check(problems, page.StatusCode == HttpStatusCode.OK, $"GET {url}: HTTP {(int)page.StatusCode}");
                if (!page.IsSuccessStatusCode) continue;
                Check(problems, TotalHeader(page) == logs.Count, $"GET {url}: X-Total-Count {TotalHeader(page)}, expected {logs.Count}");
                var text = await page.Content.ReadAsStringAsync();
                Check(problems, !text.Contains(w.BobMarker), $"GET {url}: body holds a project B log message");
                recordSeen.AddRange(Ids(JsonSerializer.Deserialize<JsonElement>(text, Json), "id"));
            }
            Check(problems, recordSeen.SequenceEqual(logs.OrderBy(l => l.LoggedAt).Select(l => l.Id)),
                $"record {recordId}: walk saw {recordSeen.Count} logs, expected {logs.Count} in time order");
        }

        // Bob's view of his own incident is unaffected by Alice's 120 rows.
        var bobLogs = await w.Bob.GetAsync($"/api/v1/incidents/{w.BobIncident}/detections/logs");
        Check(problems, TotalHeader(bobLogs) == w.BobLogs.Count, $"Bob's logs X-Total-Count {TotalHeader(bobLogs)}, expected {w.BobLogs.Count}");
        if (bobLogs.IsSuccessStatusCode)
            Check(problems, !Ids(await bobLogs.Content.ReadFromJsonAsync<JsonElement>(Json), "id").Any(w.AliceLogs.Select(l => l.Id).Contains),
                "Bob's logs include one of Alice's");

        Assert.True(problems.Count == 0, string.Join('\n', problems));
    }

    // ---------------------------------------------------------------- seeding

    private sealed record World(
        HttpClient Alice, HttpClient Bob, HttpClient Carol, Guid BobId,
        Guid AliceProject, Guid BobProject, Guid AliceIncident, Guid BobIncident,
        List<Guid> AliceRecords, Guid BobRecord, Guid StrayBobRecord,
        List<LogRecord> AliceLogs, List<Guid> BobLogs, string AliceMarker, string BobMarker);

    /// <summary>
    /// Alice owns project A, Bob owns project B and Carol is a Member of B. Each project has settings, a detector state,
    /// an auto incident and detection records with linked log records written straight to the database. Two rows point
    /// across projects on purpose (the schema does not forbid it): a link from Alice's first record to one of Bob's log
    /// records, and a project B detection record whose incident is Alice's. Bob's text carries <c>BobMarker</c>.
    /// </summary>
    private async Task<World> SeedAsync(int[] aliceLogsPerRecord)
    {
        var (alice, aliceId) = await fixture.CreateSignedInClientAsync();
        var (bob, bobId) = await fixture.CreateSignedInClientAsync();
        var (carol, carolId) = await fixture.CreateSignedInClientAsync();
        var aliceMarker = $"qa{Guid.NewGuid():N}"[..12];
        var bobMarker = $"qb{Guid.NewGuid():N}"[..12];
        var aliceProject = await ProjectAsync(aliceId, "detection isolation A");
        var bobProject = await ProjectAsync(bobId, "detection isolation B");
        var now = Now();
        var window = new DateTimeOffset(now.Year, now.Month, now.Day, now.Hour, 0, 0, TimeSpan.Zero).AddHours(-2);

        await using var db = fixture.CreateDbContext();
        db.ProjectMembers.Add(new ProjectMember { ProjectId = bobProject, UserId = carolId, Role = ProjectRole.Member });
        db.DetectionSettings.Add(new DetectionSettings { ProjectId = aliceProject, Enabled = true, Threshold = 11, UpdatedAt = now, UpdatedBy = aliceId });
        db.DetectionSettings.Add(new DetectionSettings { ProjectId = bobProject, Enabled = false, Threshold = 37, UpdatedAt = now, UpdatedBy = bobId });
        db.DetectorStates.Add(new DetectorState { ProjectId = aliceProject, NextRunAt = now, RecordsScannedTotal = 1100 });
        db.DetectorStates.Add(new DetectorState
        {
            ProjectId = bobProject, NextRunAt = now, RecordsScannedTotal = 3700, LastError = $"bob error {bobMarker}", LastErrorAt = now
        });

        var aliceIncident = AutoIncident(aliceProject, $"checkout: timeout {aliceMarker}", now);
        var bobIncident = AutoIncident(bobProject, $"billing: refused {bobMarker}", now);
        db.Incidents.AddRange(aliceIncident, bobIncident);

        var aliceRecords = new List<DetectionRecord>();
        var aliceLogs = new List<LogRecord>();
        var offset = 0;
        for (var r = 0; r < aliceLogsPerRecord.Length; r++)
        {
            var record = Record(aliceProject, aliceIncident.Id, "checkout", $"timeout {aliceMarker} <n> r{r}", window.AddMinutes(5 * r), now);
            aliceRecords.Add(record);
            db.DetectionRecords.Add(record);
            for (var n = 0; n < aliceLogsPerRecord[r]; n++, offset++)
            {
                // Distinct times across both records, so the time order alone defines the expected sequence.
                var log = Log(aliceProject, "checkout", $"timeout after 5000ms {aliceMarker} #{offset}", window.AddSeconds(offset), now);
                aliceLogs.Add(log);
                db.LogRecords.Add(log);
                db.DetectionRecordLogs.Add(new DetectionRecordLog { DetectionRecordId = record.Id, LogRecordId = log.Id });
            }
        }

        // Bob's data at the same times, so time windows alone cannot keep it out.
        var bobRecord = Record(bobProject, bobIncident.Id, "billing", $"refused {bobMarker} <n>", window, now);
        db.DetectionRecords.Add(bobRecord);
        var bobLogs = new List<LogRecord>();
        for (var n = 0; n < 4; n++)
        {
            var log = Log(bobProject, "billing", $"connection refused {bobMarker} #{n}", window.AddSeconds(n), now);
            bobLogs.Add(log);
            db.LogRecords.Add(log);
            db.DetectionRecordLogs.Add(new DetectionRecordLog { DetectionRecordId = bobRecord.Id, LogRecordId = log.Id });
        }

        // Cross-project rows: Alice's record linked to Bob's log, and a project B record on Alice's incident with a link to
        // another of Bob's logs. The endpoints filter both out by project.
        db.DetectionRecordLogs.Add(new DetectionRecordLog { DetectionRecordId = aliceRecords[0].Id, LogRecordId = bobLogs[0].Id });
        var stray = Record(bobProject, aliceIncident.Id, "billing", $"stray {bobMarker} <n>", window.AddMinutes(5), now);
        db.DetectionRecords.Add(stray);
        db.DetectionRecordLogs.Add(new DetectionRecordLog { DetectionRecordId = stray.Id, LogRecordId = bobLogs[1].Id });

        await db.SaveChangesAsync();
        return new World(alice, bob, carol, bobId, aliceProject, bobProject, aliceIncident.Id, bobIncident.Id,
            aliceRecords.Select(r => r.Id).ToList(), bobRecord.Id, stray.Id, aliceLogs, bobLogs.Select(l => l.Id).ToList(), aliceMarker, bobMarker);
    }

    private async Task<Guid> ProjectAsync(Guid ownerId, string name)
    {
        await using var db = fixture.CreateDbContext();
        var project = new Project { Id = Guid.NewGuid(), Name = name, Origin = DataOrigin.Demo, CreatedAt = DateTimeOffset.UtcNow };
        db.Projects.Add(project);
        db.ProjectMembers.Add(new ProjectMember { ProjectId = project.Id, UserId = ownerId, Role = ProjectRole.Owner });
        await db.SaveChangesAsync();
        return project.Id;
    }

    private static Incident AutoIncident(Guid projectId, string title, DateTimeOffset at) => new()
    {
        Id = Guid.NewGuid(), ProjectId = projectId, Title = title, Description = "detection isolation test data",
        Severity = IncidentSeverity.High, Source = "auto:logs", Origin = DataOrigin.Demo, CreatedAt = at,
        IdempotencyKey = "auto:logs:" + Guid.NewGuid().ToString("N")
    };

    private static DetectionRecord Record(Guid projectId, Guid incidentId, string service, string pattern, DateTimeOffset windowStart, DateTimeOffset at) => new()
    {
        Id = Guid.NewGuid(), ProjectId = projectId, IncidentId = incidentId, Service = service, MessagePattern = pattern,
        WindowStart = windowStart, WindowEnd = windowStart.AddMinutes(5), WindowMinutes = 5, Threshold = 10,
        RecordCount = 12, HighestLevel = LogSeverity.Error, FirstLoggedAt = windowStart, LastLoggedAt = windowStart.AddMinutes(4),
        Outcome = LogDetectionOutcome.Opened, Origin = DataOrigin.Demo, CreatedAt = at
    };

    private static LogRecord Log(Guid projectId, string service, string message, DateTimeOffset loggedAt, DateTimeOffset at) => new()
    {
        Id = Guid.NewGuid(), ProjectId = projectId, Source = "app.jsonl", LoggedAt = loggedAt, Level = LogSeverity.Error,
        Service = service, Message = message, Origin = DataOrigin.Demo, IngestedAt = at
    };

    // ---------------------------------------------------------------- helpers (copies of the ListViewTests ones)

    /// <summary>UTC, truncated to milliseconds so values survive the PostgreSQL round trip unchanged.</summary>
    private static DateTimeOffset Now()
    {
        var now = DateTimeOffset.UtcNow;
        return new DateTimeOffset(now.Ticks - now.Ticks % TimeSpan.TicksPerMillisecond, TimeSpan.Zero);
    }

    private static void Check(List<string> problems, bool ok, string problem)
    {
        if (!ok) problems.Add(problem);
    }

    private static int? TotalHeader(HttpResponseMessage r) =>
        r.Headers.TryGetValues("X-Total-Count", out var values) && int.TryParse(values.FirstOrDefault(), out var total) ? total : null;

    private static List<Guid> Ids(JsonElement array, string field) =>
        array.ValueKind == JsonValueKind.Array ? array.EnumerateArray().Select(e => e.GetProperty(field).GetGuid()).ToList() : [];
}
