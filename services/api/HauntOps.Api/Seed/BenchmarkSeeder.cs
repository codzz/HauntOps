using System.Text.Json;
using HauntOps.Domain;
using HauntOps.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;

namespace HauntOps.Api.Seed;

/// <summary>
/// Loads the benchmark incidents (benchmark/scenarios/*/scenario.json) into the demo profile when HAUNTOPS_BENCHMARK_DIR
/// is set. Each scenario becomes a project owned by the demo user, with its incident, its local repository
/// (local:&lt;id&gt;, built by the worker from the scenario's history) and its logs. Everything is Origin = Demo and every
/// name says BENCHMARK DATA. The scenario's answer is never read here, so it never reaches the investigation.
/// </summary>
public static class BenchmarkSeeder
{
    public const string ProjectNameSuffix = "(BENCHMARK DATA)";

    private static readonly JsonSerializerOptions ScenarioJson = new(JsonSerializerDefaults.Web);

    private sealed record Scenario(
        string? Id, string? Title, string? Description, string? Severity, DateTimeOffset? OccurredAt, string[]? Services);

    public static async Task SeedAsync(
        HauntOpsDbContext db, IPasswordHasher<User> hasher, string benchmarkDirectory, ILogger logger, CancellationToken ct)
    {
        if (!Directory.Exists(benchmarkDirectory))
        {
            logger.LogWarning("HAUNTOPS_BENCHMARK_DIR is set to {Dir}, which does not exist. No benchmark incidents were loaded.",
                benchmarkDirectory);
            return;
        }

        var projects = new List<DemoSeeder.DemoProject>();
        foreach (var folder in Directory.GetDirectories(benchmarkDirectory).OrderBy(d => d, StringComparer.Ordinal))
        {
            var file = Path.Combine(folder, "scenario.json");
            if (!File.Exists(file)) continue;
            projects.Add(ToProject(Path.GetFileName(folder), await File.ReadAllTextAsync(file, ct)));
        }

        var user = await DemoSeeder.SeedUserAsync(db, hasher, ct);
        await DemoSeeder.SeedProjectsAsync(db, user, projects, benchmarkDirectory, logger, ct);
        logger.LogInformation("Benchmark: {Count} benchmark incident(s) loaded from {Dir} (labelled BENCHMARK DATA).",
            projects.Count, benchmarkDirectory);
    }

    /// <summary>Reads one scenario.json. Only the incident fields are read; the answer is ignored.</summary>
    internal static DemoSeeder.DemoProject ToProject(string folderName, string json)
    {
        var s = JsonSerializer.Deserialize<Scenario>(json, ScenarioJson)
                ?? throw new InvalidDataException($"Benchmark scenario {folderName} is empty.");
        string Required(string? value, string field) => string.IsNullOrWhiteSpace(value)
            ? throw new InvalidDataException($"Benchmark scenario {folderName} has no {field}.")
            : value.Trim();

        var id = Required(s.Id, "id");
        var title = Required(s.Title, "title");
        if (!Enum.TryParse<IncidentSeverity>(s.Severity, ignoreCase: true, out var severity))
            throw new InvalidDataException($"Benchmark scenario {folderName} has an unknown severity \"{s.Severity}\".");
        if (s.OccurredAt is null)
            throw new InvalidDataException($"Benchmark scenario {folderName} has no occurredAt.");
        if (s.Services is not { Length: > 0 })
            throw new InvalidDataException($"Benchmark scenario {folderName} lists no services.");
        if (!title.Contains(ProjectNameSuffix, StringComparison.Ordinal)) title = $"{title} {ProjectNameSuffix}";

        return new DemoSeeder.DemoProject(
            $"Benchmark {id} {ProjectNameSuffix}",
            "Benchmark incident with invented data. Nothing here is live customer data.",
            folderName, title, Required(s.Description, "description"), severity, s.OccurredAt.Value, s.Services);
    }
}
