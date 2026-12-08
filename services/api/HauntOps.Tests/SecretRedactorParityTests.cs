using System.Text.Json;
using HauntOps.Infrastructure.Security;

namespace HauntOps.Tests;

/// <summary>
/// Pins <see cref="SecretRedactor"/> to the shared <c>redaction</c> vectors in <c>testdata/detection-vectors.json</c>,
/// the same vectors the worker's <c>safety.redact</c> is tested against, so the two implementations stay in step.
/// </summary>
public class SecretRedactorParityTests
{
    private static readonly Lazy<IReadOnlyDictionary<string, (string Input, string Expected)>> Vectors = new(Load);

    public static TheoryData<string> VectorNames()
    {
        var data = new TheoryData<string>();
        foreach (var name in Vectors.Value.Keys) data.Add(name);
        return data;
    }

    [Fact]
    public void Redaction_vectors_are_present()
    {
        Assert.NotEmpty(Vectors.Value);
    }

    [Theory]
    [MemberData(nameof(VectorNames))]
    public void Redact_matches_the_shared_vector(string name)
    {
        var (input, expected) = Vectors.Value[name];
        Assert.Equal(expected, SecretRedactor.Redact(input));
    }

    /// <summary>Text is redacted at more than one stage: a second pass must leave the markers as they are.</summary>
    [Theory]
    [MemberData(nameof(VectorNames))]
    public void Redacting_twice_changes_nothing_more(string name)
    {
        var (input, _) = Vectors.Value[name];
        var once = SecretRedactor.Redact(input);
        Assert.Equal(once, SecretRedactor.Redact(once));
    }

    [Theory]
    [InlineData("-token", 1400)]
    [InlineData("a_", 4000)]
    [InlineData("_password", 900)]
    [InlineData("x-api-key-", 800)]
    [InlineData("\"token\"", 1100)]
    public void Long_hostile_lines_are_redacted_quickly(string unit, int times)
    {
        // Log lines are up to 8,000 characters and come from the monitored application.
        var line = string.Concat(Enumerable.Repeat(unit, times));
        var watch = System.Diagnostics.Stopwatch.StartNew();
        SecretRedactor.Redact(line);
        Assert.True(watch.ElapsedMilliseconds < 200, $"took {watch.ElapsedMilliseconds} ms");
    }

    private static IReadOnlyDictionary<string, (string Input, string Expected)> Load()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(LogsAndEvidenceTests.RepoFile("testdata", "detection-vectors.json")));
        var vectors = new Dictionary<string, (string Input, string Expected)>(StringComparer.Ordinal);
        foreach (var vector in doc.RootElement.GetProperty("redaction").EnumerateArray())
        {
            var name = vector.GetProperty("name").GetString()!;
            // Duplicate names would silently hide a vector, so Add throws on them.
            vectors.Add(name, (vector.GetProperty("input").GetString()!, vector.GetProperty("expected").GetString()!));
        }
        return vectors;
    }
}
