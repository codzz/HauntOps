using System.Text.Json;
using System.Text.RegularExpressions;
using HauntOps.Domain;
using HauntOps.Infrastructure.Security;

namespace HauntOps.Api.Approvals;

/// <summary>The parts of an action's text that people may change. A Slack message has text; a Jira issue has a summary and a description.</summary>
public record EditActionRequest(int? Version, string? Text, string? Summary, string? Description);

/// <summary>
/// Checks edited text and builds the payload from it. The text is cleaned once, here, so what is stored is what people
/// see and what is sent. The Jira issue type and the destination cannot be changed.
/// </summary>
public static partial class ActionText
{
    public const int MaxSlackText = 3000, MaxJiraSummary = 250, MaxJiraDescription = 8000;
    public const string DemoLabel = "[DEMO DATA]";

    /// <summary>The new payload, the current one when nothing changed, or null with errors by field.</summary>
    public static string? Edit(Approval approval, EditActionRequest request, out Dictionary<string, string[]> errors)
    {
        errors = [];
        using var current = JsonDocument.Parse(approval.Payload);
        var jira = approval.ActionType == ActionExecutor.JiraIssue;
        if (jira && request.Text is not null) errors["text"] = ["A Jira issue has a summary and a description, not a text."];
        if (!jira && request.Summary is not null) errors["summary"] = ["A Slack message has only a text."];
        if (!jira && request.Description is not null) errors["description"] = ["A Slack message has only a text."];
        if (errors.Count > 0) return null;

        string Field(string name) => current.RootElement.GetProperty(name).GetString() ?? "";
        if (jira ? request.Summary == Field("summary") && request.Description == Field("description") : request.Text == Field("text"))
            return approval.Payload;

        var demo = approval.Origin == DataOrigin.Demo;
        if (!jira)
        {
            var text = Clean("text", request.Text, MaxSlackText, oneLine: false, demo, errors);
            return errors.Count > 0 ? null : JsonSerializer.Serialize(new { text });
        }
        var summary = Clean("summary", request.Summary, MaxJiraSummary, oneLine: true, demo, errors);
        var description = Clean("description", request.Description, MaxJiraDescription, oneLine: false, demo, errors);
        return errors.Count > 0 ? null : JsonSerializer.Serialize(new { issueType = Field("issueType"), summary, description });
    }

    private static string Clean(string field, string? value, int max, bool oneLine, bool demo, Dictionary<string, string[]> errors)
    {
        // Several empty lines become one: Jira refuses empty paragraphs.
        var text = ExtraLines().Replace((value ?? "").ReplaceLineEndings("\n").Trim(), "\n\n");
        string? error = null;
        if (text.Length == 0) error = "This cannot be empty.";
        else if (text.Length > max) error = $"This must be {max} characters or fewer.";
        else if (oneLine && text.Contains('\n')) error = "This must be a single line.";
        else if (Hidden().IsMatch(text)) error = "This contains control characters that would not be visible to the person who approves it.";
        else if (demo && !text.StartsWith(DemoLabel, StringComparison.Ordinal)) error = $"This is demo data, so it must keep starting with {DemoLabel}.";
        else
        {
            try
            {
                text = SecretRedactor.Redact(text);
                if (text.Length > max) error = $"This must be {max} characters or fewer after secrets are replaced.";
            }
            catch (RegexMatchTimeoutException)
            {
                error = "This text could not be checked for secrets. Make it shorter or simpler.";
            }
        }
        if (error is not null) errors[field] = [error];
        return text;
    }

    [GeneratedRegex(@"\n{3,}")]
    private static partial Regex ExtraLines();

    /// <summary>Control characters other than line breaks and tabs, and marks that reorder text on screen.</summary>
    [GeneratedRegex(@"[\p{Cc}\u202A-\u202E\u2066-\u2069-[\n\t]]")]
    private static partial Regex Hidden();
}
