using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using HauntOps.Api.Email;
using HauntOps.Api.Integrations;
using HauntOps.Domain;
using HauntOps.Infrastructure.Persistence;
using HauntOps.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;

namespace HauntOps.Api.Approvals;

/// <summary>What happened when an approved action ran. Only Executed means the provider accepted it.</summary>
public record ExecutionOutcome(ApprovalStatus Status, string Result, string? ExternalUrl);

/// <summary>
/// Runs approved actions against Jira and Slack with the project's stored credentials. Sends exactly the payload that
/// was shown when the action was proposed. Without a configured integration nothing is sent and the outcome says so.
/// </summary>
public sealed class ActionExecutor(HauntOpsDbContext db, SecretProtector protector, IHttpClientFactory httpFactory, ILogger<ActionExecutor> logger)
{
    public const string JiraIssue = "jira.create_issue";
    public const string SlackMessage = "slack.notify";
    public static readonly string[] ActionTypes = [JiraIssue, SlackMessage];

    public static IntegrationKind KindOf(string actionType) => actionType == JiraIssue ? IntegrationKind.Jira : IntegrationKind.Slack;

    public async Task<ExecutionOutcome> ExecuteAsync(Approval approval, CancellationToken ct)
    {
        var kind = KindOf(approval.ActionType);
        var integration = await db.Integrations.FirstOrDefaultAsync(i => i.ProjectId == approval.ProjectId && i.Kind == kind, ct);
        if (integration?.SecretCiphertext is null)
            return new ExecutionOutcome(ApprovalStatus.NotExecuted, $"not executed: integration not configured ({kind} is not set up for this project).", null);
        if (!protector.IsConfigured)
            return new ExecutionOutcome(ApprovalStatus.NotExecuted, "not executed: HAUNTOPS_ENCRYPTION_KEY is not set, so the stored credential cannot be read.", null);
        string secret;
        try
        {
            secret = protector.Unprotect(integration.SecretCiphertext, IntegrationEndpoints.AssociatedData(integration));
        }
        catch (CryptographicException)
        {
            return new ExecutionOutcome(ApprovalStatus.NotExecuted, "not executed: the stored credential cannot be decrypted with the current key. Save it again.", null);
        }

        // The owner approved one destination. If the integration now points elsewhere, nothing is sent.
        if (approval.DestinationFingerprint != Fingerprint(integration, secret))
            return new ExecutionOutcome(ApprovalStatus.NotExecuted,
                $"not executed: {kind} was not set up, or pointed somewhere else, when this action was proposed. Propose it again.", null);

        using var payload = JsonDocument.Parse(approval.Payload);
        try
        {
            var (outcome, status) = kind == IntegrationKind.Jira
                ? await JiraAsync(integration, secret, payload.RootElement, ct)
                : await SlackAsync(secret, payload.RootElement, ct);
            if (outcome.Status == ApprovalStatus.ExecutionFailed)
                logger.LogWarning("Approved action {ApprovalId} failed: {Kind} answered HTTP {Status}.", approval.Id, kind, (int)status);
            return outcome;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            logger.LogWarning("Approved action {ApprovalId} failed: {Kind} could not be reached: {Error}", approval.Id, kind, FailureText.Describe(ex));
            // The request may or may not have reached the provider; say so instead of guessing.
            return new ExecutionOutcome(ApprovalStatus.ExecutionFailed,
                $"{kind} could not be reached ({(ex is TaskCanceledException ? "timed out" : ex.GetType().Name)}). It is unknown whether the action took effect; check {kind} before retrying.", null);
        }
    }

    /// <summary>
    /// Where an action would be sent with this integration, or null when that cannot be told (not set up, or the stored
    /// credential cannot be read). Recorded at proposal and compared before sending.
    /// </summary>
    public string? Destination(Integration? integration)
    {
        if (integration?.SecretCiphertext is null || !protector.IsConfigured) return null;
        try
        {
            return Fingerprint(integration, protector.Unprotect(integration.SecretCiphertext, IntegrationEndpoints.AssociatedData(integration)));
        }
        catch (CryptographicException)
        {
            return null;
        }
    }

    /// <summary>
    /// A hash of the address: Jira's site and project (a new token keeps the destination), or Slack's webhook, which is
    /// itself the address of the channel and is never stored in the clear.
    /// </summary>
    private static string Fingerprint(Integration integration, string secret)
    {
        var address = secret;
        if (integration.Kind == IntegrationKind.Jira)
        {
            using var config = JsonDocument.Parse(integration.Config);
            address = $"{config.RootElement.GetProperty("siteUrl").GetString()!.TrimEnd('/')}\n{config.RootElement.GetProperty("projectKey").GetString()}";
        }
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(address)));
    }

    private async Task<(ExecutionOutcome Outcome, HttpStatusCode Status)> JiraAsync(Integration integration, string token, JsonElement payload, CancellationToken ct)
    {
        using var config = JsonDocument.Parse(integration.Config);
        var site = config.RootElement.GetProperty("siteUrl").GetString()!.TrimEnd('/');
        var email = config.RootElement.GetProperty("email").GetString()!;
        var key = config.RootElement.GetProperty("projectKey").GetString()!;
        var body = new
        {
            fields = new
            {
                project = new { key },
                issuetype = new { name = payload.GetProperty("issueType").GetString() },
                summary = payload.GetProperty("summary").GetString(),
                description = AtlassianDocument(payload.GetProperty("description").GetString()!),
                labels = new[] { "hauntops" }
            }
        };
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{site}/rest/api/3/issue") { Content = JsonContent.Create(body) };
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{email}:{token}")));
        request.Headers.Accept.ParseAdd("application/json");
        using var response = await httpFactory.CreateClient(ConnectionTester.HttpClientName).SendAsync(request, ct);
        var text = await response.Content.ReadAsStringAsync(ct);
        if (response.StatusCode == HttpStatusCode.Created)
        {
            using var created = JsonDocument.Parse(text);
            var issue = created.RootElement.GetProperty("key").GetString();
            return (new ExecutionOutcome(ApprovalStatus.Executed, $"Jira issue {issue} created in project {key}.", $"{site}/browse/{issue}"), response.StatusCode);
        }
        return (new ExecutionOutcome(ApprovalStatus.ExecutionFailed, $"Jira refused the issue (HTTP {(int)response.StatusCode}){JiraErrors(text)}.", null), response.StatusCode);
    }

    private async Task<(ExecutionOutcome Outcome, HttpStatusCode Status)> SlackAsync(string webhook, JsonElement payload, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, webhook)
        {
            Content = JsonContent.Create(new { text = payload.GetProperty("text").GetString() })
        };
        using var response = await httpFactory.CreateClient(ConnectionTester.HttpClientName).SendAsync(request, ct);
        var text = (await response.Content.ReadAsStringAsync(ct)).Trim();
        var outcome = response.StatusCode == HttpStatusCode.OK
            ? new ExecutionOutcome(ApprovalStatus.Executed, "Slack accepted the message.", null)
            : new ExecutionOutcome(ApprovalStatus.ExecutionFailed,
                $"Slack refused the message (HTTP {(int)response.StatusCode}{(text.Length is > 0 and < 100 ? ": " + text : "")}).", null);
        return (outcome, response.StatusCode);
    }

    /// <summary>Jira's own error messages for fields, without echoing the request.</summary>
    private static string JiraErrors(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            var parts = new List<string>();
            if (doc.RootElement.TryGetProperty("errorMessages", out var messages) && messages.ValueKind == JsonValueKind.Array)
                parts.AddRange(messages.EnumerateArray().Select(m => m.GetString() ?? "").Where(m => m.Length > 0));
            if (doc.RootElement.TryGetProperty("errors", out var errors) && errors.ValueKind == JsonValueKind.Object)
                parts.AddRange(errors.EnumerateObject().Select(e => $"{e.Name}: {e.Value.GetString()}"));
            var joined = string.Join("; ", parts);
            return joined.Length == 0 ? "" : ": " + (joined.Length > 300 ? joined[..300] : joined);
        }
        catch (JsonException)
        {
            return "";
        }
    }

    /// <summary>Jira Cloud requires descriptions in Atlassian Document Format; plain paragraphs are enough here.</summary>
    private static object AtlassianDocument(string text) => new
    {
        type = "doc",
        version = 1,
        content = text.Split("\n\n").Select(p => new
        {
            type = "paragraph",
            content = new[] { new { type = "text", text = p } }
        }).ToArray()
    };
}
