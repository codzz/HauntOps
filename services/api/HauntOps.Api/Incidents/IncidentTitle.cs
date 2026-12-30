using System.Globalization;

namespace HauntOps.Api.Incidents;

/// <summary>
/// An incident title is one line: it ends up in email subjects, chat messages and lists. Line breaks and other control
/// characters become spaces instead of an error, so an alert is never lost over one. So do the characters that force
/// text direction, which can make a title read differently from what it says. Other invisible characters stay: emoji and
/// several scripts need joiners.
/// </summary>
public static class IncidentTitle
{
    public static string Clean(string? title) =>
        string.Concat((title ?? "").Select(c => IsControl(c) || ForcesDirection(c) ? ' ' : c)).Trim();

    // Embeddings and overrides (U+202A to U+202E) and isolates (U+2066 to U+2069).
    private static bool ForcesDirection(char c) => c is >= '\u202A' and <= '\u202E' or >= '\u2066' and <= '\u2069';

    private static bool IsControl(char c) =>
        char.GetUnicodeCategory(c) is UnicodeCategory.Control or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator;
}
