using System.Text.Json;
using HauntOps.Domain;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;

namespace HauntOps.Tests;

[Collection("postgres")]
public class BenchmarkSeederTests(PostgresFixture fixture)
{
    [Fact]
    public async Task Benchmark_dir_loads_every_scenario_once_without_its_answer()
    {
        var scenariosDir = Path.GetDirectoryName(Path.GetDirectoryName(
            LogsAndEvidenceTests.RepoFile("benchmark", "scenarios", "b01", "scenario.json")))!;
        for (var start = 0; start < 2; start++) // a second start must not load anything again
        {
            using var app = fixture.WithWebHostBuilder(b => b
                .UseSetting("HAUNTOPS_PROFILE", "demo")
                .UseSetting("HAUNTOPS_BENCHMARK_DIR", scenariosDir));
            _ = app.CreateClient();
        }

        await using var db = fixture.CreateDbContext();
        var folders = Directory.GetDirectories(scenariosDir).Where(d => File.Exists(Path.Combine(d, "scenario.json"))).ToList();
        Assert.Equal(25, folders.Count);
        foreach (var folder in folders)
        {
            var name = Path.GetFileName(folder);
            using var scenario = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(folder, "scenario.json")));
            var root = scenario.RootElement;
            var id = root.GetProperty("id").GetString();

            var project = await db.Projects.SingleAsync(p => p.Origin == DataOrigin.Demo && p.Name == $"Benchmark {id} (BENCHMARK DATA)");
            Assert.Equal(RepositoryKind.Local, project.RepositoryKind);
            Assert.Equal($"local:{name}", project.RepositoryUrl);

            var incident = await db.Incidents.SingleAsync(i => i.ProjectId == project.Id);
            Assert.Equal(DataOrigin.Demo, incident.Origin);
            Assert.Equal(root.GetProperty("occurredAt").GetDateTimeOffset(), incident.OccurredAt);
            Assert.Contains("(BENCHMARK DATA)", incident.Title);
            var answer = root.GetProperty("answer");
            var answerTexts = new List<string>();
            if (answer.TryGetProperty("commitMessage", out var message)) answerTexts.Add(message.GetString()!);
            if (answer.TryGetProperty("causeTerms", out var terms)) answerTexts.AddRange(terms.EnumerateArray().Select(t => t.GetString()!));
            foreach (var text in answerTexts)
                Assert.DoesNotContain(text, incident.Title + incident.Description, StringComparison.OrdinalIgnoreCase);

            var services = root.GetProperty("services").EnumerateArray().Select(s => s.GetString()).Order().ToList();
            Assert.Equal(services, await db.ProjectServices.Where(s => s.ProjectId == project.Id).Select(s => s.Name).OrderBy(n => n).ToListAsync());

            var lines = File.ReadLines(Path.Combine(folder, "logs", "app.jsonl")).Count(l => l.Trim().Length > 0);
            Assert.Equal(lines, await db.LogRecords.CountAsync(l => l.ProjectId == project.Id && l.Origin == DataOrigin.Demo));
        }
    }
}
