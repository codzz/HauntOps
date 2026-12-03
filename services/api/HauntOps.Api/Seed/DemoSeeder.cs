using System.Text.Json;
using System.Text.Json.Serialization;
using HauntOps.Api.Logs;
using HauntOps.Contracts.LogIngestRequestSchema;
using HauntOps.Domain;
using HauntOps.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace HauntOps.Api.Seed;

/// <summary>
/// Seeds clearly labelled demo data for the "demo" profile. Everything created here has Origin = Demo
/// and a "(DEMO DATA)" suffix in its name, so it can never be mistaken for live customer data.
/// The demo user gets a random password nobody knows; it signs in through the demo-login endpoint only.
/// Every step is idempotent, so an existing demo database picks up steps added later.
/// </summary>
public static class DemoSeeder
{
    public const string DemoEmail = "demo@hauntops.local";
    public const string DemoProjectName = "Sample e-commerce (DEMO DATA)";
    public static readonly DateTimeOffset DemoOccurredAt = new(2026, 1, 15, 10, 0, 0, TimeSpan.Zero);
    // Services of the demo fixture in demo/sample-ecommerce. Demo-only; the investigation engine never names them.
    private static readonly string[] DemoServices = ["order-service", "payment-service", "customer-service"];

    private static readonly JsonSerializerOptions FixtureJson = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    public static async Task SeedAsync(
        HauntOpsDbContext db, IPasswordHasher<User> hasher, string? demoDirectory, ILogger logger, CancellationToken ct)
    {
        var project = await SeedUserProjectAndIncidentAsync(db, hasher, ct);
        await SeedServicesAsync(db, project.Id, ct);
        await SeedLogsAsync(db, project.Id, demoDirectory, logger, ct);
    }

    private static async Task<Project> SeedUserProjectAndIncidentAsync(HauntOpsDbContext db, IPasswordHasher<User> hasher, CancellationToken ct)
    {
        var existing = await db.Projects
            .Where(p => p.Origin == DataOrigin.Demo && p.Name == DemoProjectName &&
                        db.ProjectMembers.Any(m => m.ProjectId == p.Id && db.Users.Any(u => u.Id == m.UserId && u.Email == DemoEmail)))
            .FirstOrDefaultAsync(ct);
        if (existing is not null) return existing;

        var now = DateTimeOffset.UtcNow;
        var user = await db.Users.FirstOrDefaultAsync(u => u.Email == DemoEmail, ct);
        if (user is null)
        {
            user = new User
            {
                Id = Guid.NewGuid(), Email = DemoEmail, DisplayName = "Demo User (DEMO DATA)",
                Origin = DataOrigin.Demo, CreatedAt = now
            };
            user.PasswordHash = hasher.HashPassword(user, Guid.NewGuid().ToString("N"));
            db.Users.Add(user);
        }

        var project = new Project
        {
            Id = Guid.NewGuid(), Name = DemoProjectName,
            Description = "Demo project with simulated fixtures. Nothing here is live customer data.",
            Origin = DataOrigin.Demo, CreatedAt = now
        };
        var incident = new Incident
        {
            Id = Guid.NewGuid(), ProjectId = project.Id,
            Title = "Checkout returns HTTP 500 after latest deploy (DEMO DATA)",
            Description = "Simulated incident for the demo project. Customers report failures when placing orders. " +
                          "Use Investigate to run the demo investigation.",
            Severity = IncidentSeverity.High, Status = IncidentStatus.Open, Source = "demo",
            // Fixed start time: it is part of the model input, so recorded demo runs replay on every fresh install,
            // and it lines up with the demo log fixture.
            Origin = DataOrigin.Demo, OccurredAt = DemoOccurredAt, CreatedAt = now
        };

        db.Projects.Add(project);
        db.ProjectMembers.Add(new ProjectMember { ProjectId = project.Id, UserId = user.Id, Role = ProjectRole.Owner });
        db.Incidents.Add(incident);
        await db.SaveChangesAsync(ct);
        return project;
    }

    private static async Task SeedServicesAsync(HauntOpsDbContext db, Guid projectId, CancellationToken ct)
    {
        var existing = await db.ProjectServices.Where(s => s.ProjectId == projectId).Select(s => s.Name).ToListAsync(ct);
        foreach (var name in DemoServices.Except(existing))
            db.ProjectServices.Add(new ProjectService { Id = Guid.NewGuid(), ProjectId = projectId, Name = name });
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Ingests demo/sample-ecommerce/logs/*.jsonl through the normal ingestion checks. Records already stored are skipped.</summary>
    private static async Task SeedLogsAsync(HauntOpsDbContext db, Guid projectId, string? demoDirectory, ILogger logger, CancellationToken ct)
    {
        var logsDir = demoDirectory is null ? null : Path.Combine(demoDirectory, "sample-ecommerce", "logs");
        if (logsDir is null || !Directory.Exists(logsDir))
        {
            logger.LogWarning("Demo log fixture not found (HAUNTOPS_DEMO_DIR={Dir}). The demo project has no logs, " +
                              "so the log investigator will report that logs are unavailable.", demoDirectory ?? "(not set)");
            return;
        }

        foreach (var file in Directory.GetFiles(logsDir, "*.jsonl").OrderBy(f => f, StringComparer.Ordinal))
        {
            var records = new List<LogRecordInput>();
            foreach (var line in await File.ReadAllLinesAsync(file, ct))
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                records.Add(JsonSerializer.Deserialize<LogRecordInput>(line, FixtureJson)
                            ?? throw new InvalidDataException($"Empty record in {file}."));
            }

            var accepted = 0;
            foreach (var batch in records.Chunk(LogIngestion.MaxRecordsPerRequest))
            {
                var request = new LogIngestRequest { Source = Path.GetFileName(file), Records = [.. batch] };
                var errors = LogIngestion.Validate(request, DateTimeOffset.UtcNow);
                if (errors.Count > 0)
                    throw new InvalidDataException($"Demo log fixture {file} is invalid: " +
                                                   string.Join("; ", errors.Select(e => $"{e.Key}: {e.Value[0]}")));
                accepted += (await LogIngestion.StoreAsync(db, projectId, request, DataOrigin.Demo, ct)).Accepted;
            }
            if (accepted > 0)
                logger.LogInformation("Demo profile: ingested {Count} demo log records from {File} (labelled DEMO DATA).", accepted, Path.GetFileName(file));
        }
    }
}
