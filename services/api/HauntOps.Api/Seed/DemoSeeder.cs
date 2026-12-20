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
/// Fixture names live only here (and in demo/); the investigation engine never names them.
/// </summary>
public static class DemoSeeder
{
    public const string DemoEmail = "demo@hauntops.local";
    public const string DemoProjectName = "Sample e-commerce (DEMO DATA)";
    public const string InventoryProjectName = "Inventory service (DEMO DATA)";
    public static readonly DateTimeOffset DemoOccurredAt = new(2026, 1, 15, 10, 0, 0, TimeSpan.Zero);
    public static readonly DateTimeOffset InventoryOccurredAt = new(2026, 2, 6, 14, 30, 0, TimeSpan.Zero);

    /// <summary>One seeded project: its incident, its local repository (local:&lt;FixtureDirectory&gt;) and its logs.</summary>
    internal sealed record DemoProject(
        string Name, string Description, string FixtureDirectory, string IncidentTitle, string IncidentDescription,
        IncidentSeverity Severity, DateTimeOffset OccurredAt, string[] Services);

    // Fixed incident start times: they are part of the model input, so recorded demo runs replay on every fresh
    // install, and they line up with each fixture's log file.
    private static readonly DemoProject[] Projects =
    [
        new(DemoProjectName,
            "Demo project with simulated fixtures. Nothing here is live customer data.",
            "sample-ecommerce",
            "Checkout returns HTTP 500 after latest deploy (DEMO DATA)",
            "Simulated incident for the demo project. Customers report failures when placing orders. " +
            "Use Investigate to run the demo investigation.",
            IncidentSeverity.High, DemoOccurredAt,
            ["order-service", "payment-service", "customer-service"]),
        new(InventoryProjectName,
            "Second demo project with simulated fixtures, in a different language. Nothing here is live customer data.",
            "inventory-service",
            "Stock reservations fail with KeyError after release (DEMO DATA)",
            "Simulated incident for the demo project. The storefront reports that adding items to the basket fails " +
            "for some products since the afternoon release. Use Investigate to run the demo investigation.",
            IncidentSeverity.High, InventoryOccurredAt,
            ["inventory-service", "storefront"]),
    ];

    private static readonly JsonSerializerOptions FixtureJson = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    public static async Task SeedAsync(
        HauntOpsDbContext db, IPasswordHasher<User> hasher, string? demoDirectory, ILogger logger, CancellationToken ct)
    {
        var user = await SeedUserAsync(db, hasher, ct);
        await SeedProjectsAsync(db, user, Projects, demoDirectory, logger, ct);
    }

    /// <summary>Seeds each project with its incident, repository, services and logs (read from &lt;fixtureRoot&gt;/&lt;fixture&gt;/logs).</summary>
    internal static async Task SeedProjectsAsync(
        HauntOpsDbContext db, User user, IEnumerable<DemoProject> projects, string? fixtureRoot, ILogger logger, CancellationToken ct)
    {
        foreach (var spec in projects)
        {
            var project = await SeedProjectAndIncidentAsync(db, user, spec, ct);
            await SeedRepositoryAsync(db, project, spec, ct);
            await SeedServicesAsync(db, project.Id, spec, ct);
            await SeedLogsAsync(db, project.Id, spec, fixtureRoot, logger, ct);
        }
    }

    internal static async Task<User> SeedUserAsync(HauntOpsDbContext db, IPasswordHasher<User> hasher, CancellationToken ct)
    {
        var user = await db.Users.FirstOrDefaultAsync(u => u.Email == DemoEmail, ct);
        if (user is not null) return user;
        user = new User
        {
            Id = Guid.NewGuid(), Email = DemoEmail, DisplayName = "Demo User (DEMO DATA)",
            Origin = DataOrigin.Demo, CreatedAt = DateTimeOffset.UtcNow
        };
        user.PasswordHash = hasher.HashPassword(user, Guid.NewGuid().ToString("N"));
        db.Users.Add(user);
        await db.SaveChangesAsync(ct);
        return user;
    }

    private static async Task<Project> SeedProjectAndIncidentAsync(HauntOpsDbContext db, User user, DemoProject spec, CancellationToken ct)
    {
        var existing = await db.Projects
            .Where(p => p.Origin == DataOrigin.Demo && p.Name == spec.Name &&
                        db.ProjectMembers.Any(m => m.ProjectId == p.Id && m.UserId == user.Id))
            .FirstOrDefaultAsync(ct);
        if (existing is not null) return existing;

        var now = DateTimeOffset.UtcNow;
        var project = new Project
        {
            Id = Guid.NewGuid(), Name = spec.Name, Description = spec.Description, Origin = DataOrigin.Demo, CreatedAt = now
        };
        var incident = new Incident
        {
            Id = Guid.NewGuid(), ProjectId = project.Id, Title = spec.IncidentTitle, Description = spec.IncidentDescription,
            Severity = spec.Severity, Status = IncidentStatus.Open, Source = "demo",
            Origin = DataOrigin.Demo, OccurredAt = spec.OccurredAt, CreatedAt = now
        };
        db.Projects.Add(project);
        db.ProjectMembers.Add(new ProjectMember { ProjectId = project.Id, UserId = user.Id, Role = ProjectRole.Owner });
        db.Incidents.Add(incident);
        await db.SaveChangesAsync(ct);
        return project;
    }

    /// <summary>Points the project at its fixture repository, built by the worker from demo/&lt;fixture&gt;/history.</summary>
    private static async Task SeedRepositoryAsync(HauntOpsDbContext db, Project project, DemoProject spec, CancellationToken ct)
    {
        var url = $"local:{spec.FixtureDirectory}";
        if (project.RepositoryKind == RepositoryKind.Local && project.RepositoryUrl == url) return;
        project.RepositoryKind = RepositoryKind.Local;
        project.RepositoryUrl = url;
        project.DefaultBranch = "main";
        await db.SaveChangesAsync(ct);
    }

    private static async Task SeedServicesAsync(HauntOpsDbContext db, Guid projectId, DemoProject spec, CancellationToken ct)
    {
        var existing = await db.ProjectServices.Where(s => s.ProjectId == projectId).Select(s => s.Name).ToListAsync(ct);
        foreach (var name in spec.Services.Except(existing))
            db.ProjectServices.Add(new ProjectService { Id = Guid.NewGuid(), ProjectId = projectId, Name = name });
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Ingests demo/&lt;fixture&gt;/logs/*.jsonl through the normal ingestion checks. A file already stored for the project is skipped.</summary>
    private static async Task SeedLogsAsync(
        HauntOpsDbContext db, Guid projectId, DemoProject spec, string? demoDirectory, ILogger logger, CancellationToken ct)
    {
        var logsDir = demoDirectory is null ? null : Path.Combine(demoDirectory, spec.FixtureDirectory, "logs");
        if (logsDir is null || !Directory.Exists(logsDir))
        {
            logger.LogWarning("Demo log fixture not found for {Project} (HAUNTOPS_DEMO_DIR={Dir}). It has no logs, " +
                              "so the log investigator will report that logs are unavailable.", spec.Name, demoDirectory ?? "(not set)");
            return;
        }

        foreach (var file in Directory.GetFiles(logsDir, "*.jsonl").OrderBy(f => f, StringComparer.Ordinal))
        {
            // Fixture records may carry no recordId, so ingestion cannot skip them one by one: a file already
            // loaded for this project is skipped whole, so restarting the API does not load it twice.
            var source = Path.GetFileName(file);
            if (await db.LogRecords.AnyAsync(l => l.ProjectId == projectId && l.Source == source, ct)) continue;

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
                var request = new LogIngestRequest { Source = source, Records = [.. batch] };
                var errors = LogIngestion.Validate(request, DateTimeOffset.UtcNow);
                if (errors.Count > 0)
                    throw new InvalidDataException($"Demo log fixture {file} is invalid: " +
                                                   string.Join("; ", errors.Select(e => $"{e.Key}: {e.Value[0]}")));
                accepted += (await LogIngestion.StoreAsync(db, projectId, request, DataOrigin.Demo, ct)).Accepted;
            }
            if (accepted > 0)
                logger.LogInformation("Demo profile: ingested {Count} demo log records from {File} into {Project} (labelled DEMO DATA).",
                    accepted, Path.GetFileName(file), spec.Name);
        }
    }
}
