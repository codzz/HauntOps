using System.Net;
using System.Text.Json;
using HauntOps.Domain;
using HauntOps.Infrastructure.Security;

namespace HauntOps.Tests;

/// <summary>
/// The matching-log endpoint redacts stored log messages on read (.kiro/specs/auto-incidents-from-logs, task 3.8).
/// Log records whose messages carry fake secrets from the shared <c>redaction</c> vectors in
/// <c>testdata/detection-vectors.json</c> are linked to an auto incident's detection record; the endpoint must return
/// <see cref="SecretRedactor.Redact"/> of each message and no raw secret.
/// **Validates: Requirements 7.8, 14.5**
/// </summary>
[Collection("postgres")]
public class DetectionRedactionEndpointTests(PostgresFixture fixture)
{
    /// <summary>Shared vector name and the fake secret its input carries, which must not appear in the response.</summary>
    private static readonly (string Vector, string Secret)[] SecretVectors =
    [
        ("private-key", "TESTONLYNOTAKEY"),
        ("aws-access-key", "AKIAEXAMPLE000000000"),
        ("github-token", "ghp_notARealTokenJustTestData000000"),
        ("jwt", "eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiJ0ZXN0In0.c2lnbmF0dXJlLW5vdC1yZWFs"),
        ("bearer-header", "test-token-not-real-0001"),
        ("url-credentials", "hauntops:test-password"),
        ("assignment-password", "hunter2-test"),
    ];

    [Fact]
    public async Task Matching_logs_return_redacted_messages_for_secret_bearing_records()
    {
        var inputs = LoadRedactionInputs();
        var (client, userId) = await fixture.CreateSignedInClientAsync();
        var now = Now();
        var window = new DateTimeOffset(now.Year, now.Month, now.Day, now.Hour, 0, 0, TimeSpan.Zero).AddHours(-1);

        var projectId = Guid.NewGuid();
        var incident = new Incident
        {
            Id = Guid.NewGuid(), ProjectId = projectId, Title = "checkout: secret-bearing burst", Description = "redaction test data",
            Severity = IncidentSeverity.High, Source = "auto:logs", Origin = DataOrigin.Demo, CreatedAt = now,
            IdempotencyKey = "auto:logs:" + Guid.NewGuid().ToString("N")
        };
        var record = new DetectionRecord
        {
            Id = Guid.NewGuid(), ProjectId = projectId, IncidentId = incident.Id, Service = "checkout", MessagePattern = "redaction test <n>",
            WindowStart = window, WindowEnd = window.AddMinutes(5), WindowMinutes = 5, Threshold = 5,
            RecordCount = SecretVectors.Length, HighestLevel = LogSeverity.Error, FirstLoggedAt = window, LastLoggedAt = window.AddMinutes(4),
            Outcome = LogDetectionOutcome.Opened, Origin = DataOrigin.Demo, CreatedAt = now
        };

        var originals = new Dictionary<Guid, (string Vector, string Message, string Secret)>();
        await using (var db = fixture.CreateDbContext())
        {
            db.Projects.Add(new Project { Id = projectId, Name = "detection redaction", Origin = DataOrigin.Demo, CreatedAt = now });
            db.ProjectMembers.Add(new ProjectMember { ProjectId = projectId, UserId = userId, Role = ProjectRole.Owner });
            db.Incidents.Add(incident);
            db.DetectionRecords.Add(record);
            for (var n = 0; n < SecretVectors.Length; n++)
            {
                var (vector, secret) = SecretVectors[n];
                var message = inputs[vector];
                // Guards the test against a vector edit that drops the secret, which would make the absence check vacuous.
                Assert.Contains(secret, message);
                var log = new LogRecord
                {
                    Id = Guid.NewGuid(), ProjectId = projectId, Source = "app.jsonl", LoggedAt = window.AddSeconds(n), Level = LogSeverity.Error,
                    Service = "checkout", Message = message, Origin = DataOrigin.Demo, IngestedAt = now
                };
                originals[log.Id] = (vector, message, secret);
                db.LogRecords.Add(log);
                db.DetectionRecordLogs.Add(new DetectionRecordLog { DetectionRecordId = record.Id, LogRecordId = log.Id });
            }
            await db.SaveChangesAsync();
        }

        var problems = new List<string>();
        foreach (var url in new[]
        {
            $"/api/v1/incidents/{incident.Id}/detections/logs",
            $"/api/v1/incidents/{incident.Id}/detections/logs?detectionRecordId={record.Id}",
        })
        {
            var response = await client.GetAsync(url);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var text = await response.Content.ReadAsStringAsync();

            // The raw body, not only the parsed messages, so no other field can carry a secret either.
            foreach (var (vector, secret) in SecretVectors)
                if (text.Contains(secret, StringComparison.Ordinal))
                    problems.Add($"GET {url}: body holds the raw secret of vector '{vector}'");

            var rows = JsonSerializer.Deserialize<JsonElement>(text).EnumerateArray().ToList();
            if (rows.Count != originals.Count) problems.Add($"GET {url}: {rows.Count} rows, expected {originals.Count}");
            foreach (var row in rows)
            {
                var id = row.GetProperty("id").GetGuid();
                if (!originals.TryGetValue(id, out var original))
                {
                    problems.Add($"GET {url}: unexpected log record {id}");
                    continue;
                }
                var message = row.GetProperty("message").GetString();
                var expected = SecretRedactor.Redact(original.Message);
                if (message != expected)
                    problems.Add($"GET {url}: vector '{original.Vector}' message was '{message}', expected '{expected}'");
                if (message == original.Message)
                    problems.Add($"GET {url}: vector '{original.Vector}' message was returned unredacted");
            }
        }

        Assert.True(problems.Count == 0, string.Join('\n', problems));
    }

    private static Dictionary<string, string> LoadRedactionInputs()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(LogsAndEvidenceTests.RepoFile("testdata", "detection-vectors.json")));
        return doc.RootElement.GetProperty("redaction").EnumerateArray()
            .ToDictionary(v => v.GetProperty("name").GetString()!, v => v.GetProperty("input").GetString()!, StringComparer.Ordinal);
    }

    /// <summary>UTC, truncated to milliseconds so values survive the PostgreSQL round trip unchanged.</summary>
    private static DateTimeOffset Now()
    {
        var now = DateTimeOffset.UtcNow;
        return new DateTimeOffset(now.Ticks - now.Ticks % TimeSpan.TicksPerMillisecond, TimeSpan.Zero);
    }
}
