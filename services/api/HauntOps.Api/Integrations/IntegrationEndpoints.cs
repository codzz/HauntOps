using System.Security.Claims;
using System.Text.Json;
using System.Text.RegularExpressions;
using HauntOps.Api.Approvals;
using HauntOps.Api.Auth;
using HauntOps.Api.Projects;
using HauntOps.Domain;
using HauntOps.Infrastructure.Persistence;
using HauntOps.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;

namespace HauntOps.Api.Integrations;

/// <summary>
/// ApiBase is for GitHub Enterprise only: the API address when it is not https://{host}/api/v3. Settings is for the log
/// and metric sources (Prometheus, Loki, Elastic, Azure Monitor); see ObservabilitySettings.
/// </summary>
public record SaveIntegrationRequest(string? Secret, string? SiteUrl, string? Email, string? ProjectKey, string? ChannelLabel, string? ApiBase = null,
    JsonElement? Settings = null);

public record IntegrationDto(
    IntegrationKind Kind, bool Configured, JsonElement Config, string? SecretHint, IntegrationStatus? Status,
    DateTimeOffset? LastCheckedAt, string? LastCheckResult, DateTimeOffset? UpdatedAt);

public record IntegrationList(bool CredentialStorageAvailable, string? CredentialStorageProblem, IReadOnlyList<IntegrationDto> Items);

/// <summary>
/// Per-project integrations (GitHub, Jira, Slack). Members can see status; owners configure, test and disconnect.
/// Credentials are write-only: they are encrypted on save and never returned.
/// </summary>
public static partial class IntegrationEndpoints
{
    public static void MapIntegrationEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/v1/projects/{id:guid}/integrations").RequireAuthorization();

        group.MapGet("/", async (Guid id, ClaimsPrincipal principal, HauntOpsDbContext db, SecretProtector protector, CancellationToken ct) =>
        {
            if (await RoleOf(db, id, principal.GetUserId(), ct) is null) return Results.NotFound();
            var rows = await db.Integrations.Where(i => i.ProjectId == id).ToListAsync(ct);
            var items = Enum.GetValues<IntegrationKind>().Select(kind => rows.FirstOrDefault(r => r.Kind == kind) is { } row
                ? ToDto(row)
                : new IntegrationDto(kind, false, JsonDocument.Parse("{}").RootElement.Clone(), null, null, null, null, null)).ToList();
            return Results.Ok(new IntegrationList(protector.IsConfigured, protector.Problem, items));
        });

        group.MapPut("/{kind}", async (Guid id, string kind, SaveIntegrationRequest request, ClaimsPrincipal principal,
            HauntOpsDbContext db, SecretProtector protector, HauntOps.Api.Security.OutboundGuard guard, CancellationToken ct) =>
        {
            if (!TryKind(kind, out var k)) return Results.NotFound();
            var userId = principal.GetUserId();
            var role = await RoleOf(db, id, userId, ct);
            if (role is null) return Results.NotFound();
            if (role != ProjectRole.Owner) return Results.Problem("Only project owners can configure integrations.", statusCode: StatusCodes.Status403Forbidden);
            if (!protector.IsConfigured) return Results.Problem(protector.Problem, statusCode: StatusCodes.Status409Conflict);

            var project = await db.Projects.SingleAsync(p => p.Id == id, ct);
            var existing = await db.Integrations.FirstOrDefaultAsync(i => i.ProjectId == id && i.Kind == k, ct);
            var (errors, config, usesSecret) = Validate(k, request, existing is not null, existing?.SecretCiphertext is not null, project);
            // An API address the owner typed in is checked like a self-hosted repository address.
            if (errors.Count == 0 && k == IntegrationKind.GitHub && !string.IsNullOrWhiteSpace(request.ApiBase)
                && await guard.CheckAsync(new Uri(request.ApiBase.Trim()), ct) is { } refused)
                errors["apiBase"] = [refused];
            // A saved credential never follows a log or metric source to another server: the owner must enter it again.
            if (errors.Count == 0 && usesSecret && string.IsNullOrWhiteSpace(request.Secret) && existing?.SecretCiphertext is not null
                && HasServerAddress(k)
                && !string.Equals(OriginOf(BaseUrlOrNull(existing.Config)), OriginOf(BaseUrlOf(config)), StringComparison.Ordinal))
                errors["secret"] = ["The server address changed. Enter the credential again, so a saved credential is never sent to a new server."];
            // The same for a Jira site: a token saved for one Atlassian site is never sent to another.
            if (errors.Count == 0 && k == IntegrationKind.Jira && string.IsNullOrWhiteSpace(request.Secret) && existing?.SecretCiphertext is not null
                && !string.Equals(JiraSiteOf(existing.Config), JiraSiteOf(config), StringComparison.OrdinalIgnoreCase))
                errors["secret"] = ["The Jira site changed. Enter the API token again, so a saved token is never sent to another site."];
            if (errors.Count == 0 && HasServerAddress(k)
                && await guard.CheckAsync(new Uri(BaseUrlOf(config)), ct) is { } refusedServer)
                errors["baseUrl"] = [refusedServer];
            if (errors.Count > 0) return Results.ValidationProblem(errors);

            var now = DateTimeOffset.UtcNow;
            var integration = existing ?? new Integration { Id = Guid.NewGuid(), ProjectId = id, Kind = k, CreatedBy = userId, CreatedAt = now };
            integration.Config = config;
            if (!usesSecret)
            {
                // A source without authentication keeps no credential, so an old one cannot be sent by mistake.
                integration.SecretCiphertext = null;
                integration.SecretHint = null;
            }
            else if (!string.IsNullOrWhiteSpace(request.Secret))
            {
                var secret = request.Secret.Trim();
                integration.SecretCiphertext = protector.Protect(secret, AssociatedData(integration));
                integration.SecretHint = SecretProtector.Hint(secret);
            }
            // Any change invalidates the last test result.
            integration.Status = IntegrationStatus.NotTested;
            integration.LastCheckedAt = null;
            integration.LastCheckResult = null;
            integration.UpdatedAt = now;
            if (existing is null) db.Integrations.Add(integration);
            Audit.Record(db, principal, id, existing is null ? "integration.created" : "integration.updated", "integration", k,
                new { credentialChanged = !string.IsNullOrWhiteSpace(request.Secret) });
            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException { SqlState: Npgsql.PostgresErrorCodes.UniqueViolation })
            {
                // Two first saves at once: the other one won. Saving again updates it.
                return Results.Problem("This integration was saved at the same time from somewhere else. Reload and save again.",
                    statusCode: StatusCodes.Status409Conflict);
            }
            return Results.Ok(ToDto(integration));
        }).RequireRateLimiting("actions");

        group.MapPost("/{kind}/test", async (Guid id, string kind, ClaimsPrincipal principal, HauntOpsDbContext db,
            SecretProtector protector, ConnectionTester tester, CancellationToken ct) =>
        {
            if (!TryKind(kind, out var k)) return Results.NotFound();
            var role = await RoleOf(db, id, principal.GetUserId(), ct);
            if (role is null) return Results.NotFound();
            if (role != ProjectRole.Owner) return Results.Problem("Only project owners can test integrations.", statusCode: StatusCodes.Status403Forbidden);
            var integration = await db.Integrations.FirstOrDefaultAsync(i => i.ProjectId == id && i.Kind == k, ct);
            // A log, metric or Jenkins source without authentication is tested without a credential; a host CI source uses
            // its repository host's token (anonymous when none is saved).
            var hostKind = DeploymentSettings.HostKind(k);
            var anonymous = integration is not null && (hostKind is not null
                            || ((ObservabilitySettings.IsObservability(k) || k == IntegrationKind.Jenkins)
                                && ObservabilitySettings.AuthOf(k, integration.Config) == ObservabilitySettings.AuthNone));
            if (integration is null || (integration.SecretCiphertext is null && !anonymous)) return Results.NotFound();
            if (!protector.IsConfigured) return Results.Problem(protector.Problem, statusCode: StatusCodes.Status409Conflict);

            var secret = "";
            try
            {
                if (integration.SecretCiphertext is not null) secret = protector.Unprotect(integration.SecretCiphertext, AssociatedData(integration));
                else if (hostKind is not null && await db.Integrations.FirstOrDefaultAsync(i => i.ProjectId == id && i.Kind == hostKind, ct) is { SecretCiphertext: { } hostSecret } host)
                    secret = protector.Unprotect(hostSecret, AssociatedData(host));
            }
            catch (System.Security.Cryptography.CryptographicException)
            {
                return Results.Problem("The stored credential cannot be decrypted with the current HAUNTOPS_ENCRYPTION_KEY. Save the credential again.",
                    statusCode: StatusCodes.Status409Conflict);
            }
            var project = await db.Projects.SingleAsync(p => p.Id == id, ct);
            var result = await tester.TestAsync(integration, project, secret, ct);
            integration.Status = result.Status ?? IntegrationStatus.NotTested;
            integration.LastCheckedAt = DateTimeOffset.UtcNow;
            integration.LastCheckResult = result.Message;
            Audit.Record(db, principal, id, "integration.tested", "integration", k, new { status = integration.Status.ToString(), result = result.Message });
            await db.SaveChangesAsync(ct);
            return Results.Ok(ToDto(integration));
        }).RequireRateLimiting("actions");

        group.MapDelete("/{kind}", async (Guid id, string kind, ClaimsPrincipal principal, HauntOpsDbContext db, CancellationToken ct) =>
        {
            if (!TryKind(kind, out var k)) return Results.NotFound();
            var role = await RoleOf(db, id, principal.GetUserId(), ct);
            if (role is null) return Results.NotFound();
            if (role != ProjectRole.Owner) return Results.Problem("Only project owners can disconnect integrations.", statusCode: StatusCodes.Status403Forbidden);
            var deleted = await db.Integrations.Where(i => i.ProjectId == id && i.Kind == k).ExecuteDeleteAsync(ct);
            if (deleted == 0) return Results.NotFound();
            Audit.Record(db, principal, id, "integration.deleted", "integration", k);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });
    }

    /// <summary>Kinds whose server address the owner types in: checked by the outbound guard; a credential never follows it.</summary>
    private static bool HasServerAddress(IntegrationKind kind) =>
        kind is IntegrationKind.Prometheus or IntegrationKind.Loki or IntegrationKind.Elastic or IntegrationKind.Jenkins;

    private static string? JiraSiteOf(string config)
    {
        using var doc = JsonDocument.Parse(config);
        return doc.RootElement.TryGetProperty("siteUrl", out var v) ? v.GetString()?.TrimEnd('/') : null;
    }

    private static string? BaseUrlOrNull(string config)
    {
        using var doc = JsonDocument.Parse(config);
        return doc.RootElement.TryGetProperty("baseUrl", out var b) && b.ValueKind == JsonValueKind.String ? b.GetString() : null;
    }

    private static string? OriginOf(string? url) =>
        url is not null && Uri.TryCreate(url, UriKind.Absolute, out var u) ? $"{u.Scheme}://{u.IdnHost.ToLowerInvariant()}:{u.Port}" : null;

    private static string BaseUrlOf(string config)
    {
        using var doc = JsonDocument.Parse(config);
        return doc.RootElement.GetProperty("baseUrl").GetString()!;
    }

    /// <summary>Binds a ciphertext to its row and kind. The worker uses the same string.</summary>
    public static string AssociatedData(Integration i) => $"integration:{i.Id}:{i.Kind}";

    private static Task<ProjectRole?> RoleOf(HauntOpsDbContext db, Guid projectId, Guid userId, CancellationToken ct) =>
        db.ProjectMembers.Where(m => m.ProjectId == projectId && m.UserId == userId).Select(m => (ProjectRole?)m.Role).FirstOrDefaultAsync(ct);

    private static bool TryKind(string value, out IntegrationKind kind) =>
        Enum.TryParse(value, ignoreCase: true, out kind) && Enum.IsDefined(kind);

    private static IntegrationDto ToDto(Integration i) => new(
        i.Kind, true, JsonDocument.Parse(i.Config).RootElement.Clone(), i.SecretHint, i.Status, i.LastCheckedAt, i.LastCheckResult, i.UpdatedAt);

    private static (Dictionary<string, string[]> Errors, string Config, bool UsesSecret) Validate(
        IntegrationKind kind, SaveIntegrationRequest r, bool exists, bool hasStoredSecret, Project project)
    {
        var secret = r.Secret?.Trim();
        if (DeploymentSettings.IsDeployment(kind))
        {
            var (deployErrors, deployConfig, deployUsesSecret) = DeploymentSettings.Validate(kind, r.Settings, secret, hasStoredSecret, project);
            if (!deployErrors.ContainsKey("secret") && secret is { Length: > 0 } && (secret.Length > 2000 || secret.Any(char.IsWhiteSpace)))
                deployErrors["secret"] = ["The credential must be at most 2000 characters with no spaces."];
            return (deployErrors, JsonSerializer.Serialize(deployConfig), deployUsesSecret);
        }
        if (ObservabilitySettings.IsObservability(kind))
        {
            var (sourceErrors, sourceConfig, usesSecret) = ObservabilitySettings.Validate(kind, r.Settings, secret, hasStoredSecret);
            if (!sourceErrors.ContainsKey("secret") && secret is { Length: > 0 } && (secret.Length > 2000 || secret.Any(char.IsWhiteSpace)))
                sourceErrors["secret"] = ["The credential must be at most 2000 characters with no spaces."];
            return (sourceErrors, JsonSerializer.Serialize(sourceConfig), usesSecret);
        }

        var errors = new Dictionary<string, string[]>();
        if (!exists && string.IsNullOrEmpty(secret)) errors["secret"] = ["A credential is required."];
        else if (secret is { Length: > 0 } && (secret.Length > 2000 || secret.Any(char.IsWhiteSpace)))
            errors["secret"] = ["The credential must be at most 2000 characters with no spaces."];

        object config = new { };
        switch (kind)
        {
            case IntegrationKind.GitHub:
                if (ConnectionTester.ParseGitHubRepository(project.RepositoryUrl, project.RepositoryKind) is not var (owner, repo))
                {
                    errors["repository"] = ["Set the project's repository URL to a GitHub or GitHub Enterprise repository first."];
                    break;
                }
                var apiBase = r.ApiBase?.Trim().TrimEnd('/');
                if (apiBase is { Length: > 0 } && project.RepositoryKind != RepositoryKind.GitHubEnterprise)
                    errors["apiBase"] = ["An API address is only used for GitHub Enterprise repositories."];
                else if (apiBase is { Length: > 0 } && (apiBase.Length > 500 || !Uri.TryCreate(apiBase, UriKind.Absolute, out var api) || api.Scheme != Uri.UriSchemeHttps))
                    errors["apiBase"] = ["The API address must be an https:// URL."];
                // The token belongs to the repository's server: an API address on another host would receive it. GitHub
                // Enterprise Cloud with data residency serves its API at api.<host>, which is the same server.
                else if (apiBase is { Length: > 0 } && Uri.TryCreate(project.RepositoryUrl, UriKind.Absolute, out var repoUri)
                         && new Uri(apiBase).Host is var apiHost
                         && !string.Equals(apiHost, repoUri.Host, StringComparison.OrdinalIgnoreCase)
                         && !string.Equals(apiHost, "api." + repoUri.Host, StringComparison.OrdinalIgnoreCase))
                    errors["apiBase"] = [$"The API address must be on the repository's server ({repoUri.Host} or api.{repoUri.Host})."];
                config = new { repository = $"{owner}/{repo}", apiBase = string.IsNullOrEmpty(apiBase) ? null : apiBase };
                break;
            case IntegrationKind.GitLab:
                if (project.RepositoryKind != RepositoryKind.GitLab || ConnectionTester.ParseGitLabRepository(project.RepositoryUrl) is not var (baseUrl, path))
                    errors["repository"] = ["Connect a GitLab repository to this project first."];
                else config = new { repository = path, baseUrl };
                break;
            case IntegrationKind.AzureDevOps:
                if (project.RepositoryKind != RepositoryKind.AzureDevOps || ConnectionTester.ParseAzureRepository(project.RepositoryUrl) is not var (org, azureProject, azureRepo))
                    errors["repository"] = ["Connect an Azure DevOps repository to this project first."];
                else config = new { organization = org, project = azureProject, repository = azureRepo };
                break;
            case IntegrationKind.Jira:
                var site = r.SiteUrl?.Trim().TrimEnd('/');
                if (site is null || !Uri.TryCreate(site, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
                    !uri.Host.EndsWith(".atlassian.net", StringComparison.OrdinalIgnoreCase) || uri.AbsolutePath is not ("/" or ""))
                    errors["siteUrl"] = ["Site URL must look like https://your-site.atlassian.net."];
                var email = AccountRules.NormalizeEmail(r.Email);
                if (email is null) errors["email"] = ["A valid account email is required."];
                var key = r.ProjectKey?.Trim();
                if (key is null || !JiraKey().IsMatch(key)) errors["projectKey"] = ["Project key must be 2 to 10 capital letters, digits or underscores, starting with a letter."];
                config = new { siteUrl = site, email, projectKey = key };
                break;
            case IntegrationKind.Slack:
                if (secret is { Length: > 0 } && !SlackWebhook().IsMatch(secret))
                    errors["secret"] = ["Webhook URL must start with https://hooks.slack.com/services/."];
                var label = r.ChannelLabel?.Trim();
                if (label is { Length: > 80 }) errors["channelLabel"] = ["Channel label must be 80 characters or fewer."];
                config = new { channelLabel = string.IsNullOrEmpty(label) ? null : label };
                break;
        }
        return (errors, JsonSerializer.Serialize(config), true);
    }

    [GeneratedRegex("^[A-Z][A-Z0-9_]{1,9}$")]
    private static partial Regex JiraKey();

    [GeneratedRegex(@"^https://hooks\.slack\.com/services/[A-Za-z0-9/_-]{10,200}$")]
    private static partial Regex SlackWebhook();
}
