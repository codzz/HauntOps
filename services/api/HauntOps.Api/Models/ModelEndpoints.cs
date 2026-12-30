using System.Security.Claims;
using System.Text.RegularExpressions;
using HauntOps.Api.Approvals;
using HauntOps.Api.Auth;
using HauntOps.Domain;
using HauntOps.Infrastructure.Persistence;
using HauntOps.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;

namespace HauntOps.Api.Models;

/// <summary>Null fields keep their stored value. ApiKey: a new key; ClearKey removes the stored one.</summary>
public record SaveModelSettingsRequest(string? Mode, string? Provider, string? Model, string? Endpoint, string? ApiVersion, string? ApiKey, bool ClearKey,
    List<Guid>? FallbackProfileIds = null, decimal? InputPricePerMillion = null, decimal? OutputPricePerMillion = null, bool ClearPrices = false);

/// <summary>KeyConfigured is null when the key is only given to the worker, which is the default in docker-compose.yml.</summary>
public record EnvironmentModelDto(string Mode, string Provider, string? Model, string? Endpoint, bool? KeyConfigured);

public record ModelSettingsDto(
    string Source, string Mode, string Provider, string? Model, string? Endpoint, string? ApiVersion, bool KeyConfigured, string? KeyHint,
    IntegrationStatus? Status, string? LastCheckResult, DateTimeOffset? LastCheckedAt, DateTimeOffset? UpdatedAt,
    bool CredentialStorageAvailable, string? CredentialStorageProblem, EnvironmentModelDto Environment,
    IReadOnlyList<Guid> FallbackProfileIds, decimal? InputPricePerMillion, decimal? OutputPricePerMillion);

/// <summary>
/// The model provider, chosen by administrators in Settings. Stored settings override the HAUNTOPS_MODEL_* environment
/// variables; deleting them returns to the environment. The worker reads them before every job, so no restart is needed.
/// </summary>
public static partial class ModelEndpoints
{
    public const string AssociatedData = "model-settings:1";

    /// <summary>"live" or "replay": stored settings first, then the environment. Used for labels and /config.</summary>
    public static async Task<string> EffectiveModeAsync(HauntOpsDbContext db, IConfiguration configuration, CancellationToken ct)
    {
        var stored = await db.ModelSettings.AsNoTracking().Select(m => m.Mode).FirstOrDefaultAsync(ct);
        return stored ?? EnvironmentMode(configuration);
    }

    private static string EnvironmentMode(IConfiguration c) =>
        (c["HAUNTOPS_MODEL_MODE"] ?? "replay").Trim().ToLowerInvariant() == "live" ? "live" : "replay";

    public static void MapModelEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/v1/admin/model").RequireAdmin();

        group.MapGet("", async (HauntOpsDbContext db, SecretProtector protector, CancellationToken ct) =>
            Results.Ok(ToDto(await db.ModelSettings.AsNoTracking().FirstOrDefaultAsync(ct), app.Configuration, protector)));

        group.MapPut("", async (SaveModelSettingsRequest request, ClaimsPrincipal principal, HauntOpsDbContext db, SecretProtector protector,
            CancellationToken ct) =>
        {
            var existing = await db.ModelSettings.FirstOrDefaultAsync(ct);
            var s = existing ?? new ModelSettings();
            var mode = Clean(request.Mode)?.ToLowerInvariant() ?? s.Mode;
            var provider = Clean(request.Provider)?.ToLowerInvariant() ?? s.Provider;
            var model = request.Model is null ? s.Model : request.Model.Trim();
            var endpoint = request.Endpoint is null ? s.Endpoint : Clean(request.Endpoint)?.TrimEnd('/');
            var apiVersion = request.ApiVersion is null ? s.ApiVersion : Clean(request.ApiVersion);
            var newKey = Clean(request.ApiKey);
            // A stored key belongs to the server it was entered for: after a change it is not sent to the new one.
            var dropKey = request.ClearKey || (existing is not null && newKey is null && !ModelRequests.SameServer(s, provider, endpoint));
            var keyAfterSave = newKey is not null || (!dropKey && s.SecretCiphertext is not null);

            var errors = Validate(mode, provider, model, endpoint, apiVersion, newKey, keyAfterSave);
            var fallbacks = request.FallbackProfileIds ?? s.FallbackProfileIds;
            var inputPrice = request.ClearPrices ? null : request.InputPricePerMillion ?? s.InputPricePerMillion;
            var outputPrice = request.ClearPrices ? null : request.OutputPricePerMillion ?? s.OutputPricePerMillion;
            ValidatePrices(errors, inputPrice, outputPrice);
            if (fallbacks.Count > MaxFallbacks || fallbacks.Distinct().Count() != fallbacks.Count)
                errors["fallbackProfileIds"] = [$"Choose at most {MaxFallbacks} different fallback models."];
            else if (fallbacks.Count > 0 && await db.ModelProfiles.CountAsync(p => fallbacks.Contains(p.Id), ct) != fallbacks.Count)
                errors["fallbackProfileIds"] = ["A fallback model no longer exists. Reload and choose again."];
            if (errors.Count > 0) return Results.ValidationProblem(errors);
            if (newKey is not null && !protector.IsConfigured) return Results.Problem(protector.Problem, statusCode: StatusCodes.Status409Conflict);

            s.Mode = mode;
            s.Provider = provider;
            s.Model = model;
            s.Endpoint = endpoint;
            s.ApiVersion = provider == ModelRequests.AzureOpenAi ? apiVersion : null;
            s.FallbackProfileIds = [.. fallbacks];
            s.InputPricePerMillion = inputPrice;
            s.OutputPricePerMillion = outputPrice;
            if (newKey is not null)
            {
                s.SecretCiphertext = protector.Protect(newKey, AssociatedData);
                s.SecretHint = SecretProtector.Hint(newKey);
            }
            else if (dropKey)
            {
                s.SecretCiphertext = null;
                s.SecretHint = null;
            }
            // Any change invalidates the last test.
            s.Status = IntegrationStatus.NotTested;
            s.LastCheckResult = null;
            s.LastCheckedAt = null;
            s.UpdatedBy = principal.GetUserId();
            s.UpdatedAt = DateTimeOffset.UtcNow;
            if (existing is null) db.ModelSettings.Add(s);
            Audit.Record(db, principal, null, "model_settings.updated", "model_settings", ModelSettings.SingletonId,
                new { s.Mode, s.Provider, s.Model, s.Endpoint, s.ApiVersion, keyChanged = newKey is not null || request.ClearKey,
                    fallbacks = s.FallbackProfileIds, s.InputPricePerMillion, s.OutputPricePerMillion });
            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException { SqlState: Npgsql.PostgresErrorCodes.UniqueViolation })
            {
                return Results.Problem("Another administrator saved the model settings at the same time. Reload and try again.",
                    statusCode: StatusCodes.Status409Conflict);
            }
            return Results.Ok(ToDto(s, app.Configuration, protector));
        }).RequireRateLimiting("actions");

        group.MapPost("/test", async (ClaimsPrincipal principal, HauntOpsDbContext db, SecretProtector protector, ModelConnectionTester tester,
            CancellationToken ct) =>
        {
            var s = await db.ModelSettings.FirstOrDefaultAsync(ct);
            if (s is null) return Results.Problem("Save model settings first. The environment settings are tested by the worker when it starts.",
                statusCode: StatusCodes.Status404NotFound);
            if (s.Mode != "live") return Results.Problem("Replay mode calls no model, so there is nothing to test.", statusCode: StatusCodes.Status409Conflict);
            string? key = null;
            if (s.SecretCiphertext is not null)
            {
                try
                {
                    key = protector.Unprotect(s.SecretCiphertext, AssociatedData);
                }
                catch (Exception ex) when (ex is System.Security.Cryptography.CryptographicException or InvalidOperationException)
                {
                    return Results.Problem("The stored API key cannot be decrypted with the current HAUNTOPS_ENCRYPTION_KEY. Save the key again.",
                        statusCode: StatusCodes.Status409Conflict);
                }
            }
            var result = await tester.TestAsync(s, key, ct);
            s.Status = result.Status;
            s.LastCheckResult = result.Message;
            s.LastCheckedAt = DateTimeOffset.UtcNow;
            Audit.Record(db, principal, null, "model_settings.tested", "model_settings", ModelSettings.SingletonId,
                new { status = result.Status.ToString(), result = result.Message });
            await db.SaveChangesAsync(ct);
            return Results.Ok(ToDto(s, app.Configuration, protector));
        }).RequireRateLimiting("actions");

        group.MapDelete("", async (ClaimsPrincipal principal, HauntOpsDbContext db, SecretProtector protector, CancellationToken ct) =>
        {
            var deleted = await db.ModelSettings.ExecuteDeleteAsync(ct);
            if (deleted > 0)
            {
                Audit.Record(db, principal, null, "model_settings.deleted", "model_settings", ModelSettings.SingletonId);
                await db.SaveChangesAsync(ct);
            }
            return Results.Ok(ToDto(null, app.Configuration, protector));
        });
    }

    public const int MaxFallbacks = 5;
    public const decimal MaxPrice = 1000m;

    internal static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    internal static void ValidatePrices(Dictionary<string, string[]> errors, decimal? input, decimal? output)
    {
        if (input is < 0 or > MaxPrice) errors["inputPricePerMillion"] = [$"Enter a price from 0 to {MaxPrice} per million tokens."];
        if (output is < 0 or > MaxPrice) errors["outputPricePerMillion"] = [$"Enter a price from 0 to {MaxPrice} per million tokens."];
    }

    internal static Dictionary<string, string[]> Validate(string mode, string provider, string model, string? endpoint, string? apiVersion,
        string? newKey, bool keyAfterSave)
    {
        var errors = new Dictionary<string, string[]>();
        if (mode is not ("live" or "replay")) errors["mode"] = ["Mode must be live or replay."];
        if (!ModelRequests.Providers.Contains(provider)) errors["provider"] = [$"Provider must be one of: {string.Join(", ", ModelRequests.Providers)}."];
        if (model.Length > 200 || (model.Length > 0 && !ModelName().IsMatch(model))) errors["model"] = ["Model names use letters, digits and . _ - : / @ only (at most 200)."];
        if (provider == ModelRequests.Vertex)
        {
            if (newKey is not null && GoogleServiceAccount.Parse(newKey).Error is { } accountError) errors["apiKey"] = [accountError];
        }
        else if (newKey is { } k && (k.Length > 2000 || k.Any(char.IsWhiteSpace)))
            errors["apiKey"] = ["The API key must be at most 2000 characters with no spaces."];
        var regional = provider is ModelRequests.Bedrock or ModelRequests.Vertex;
        if (endpoint is not null && !(regional && ModelRequests.IsRegion(endpoint)) &&
            (endpoint.Length > 500 || !Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) ||
             (uri.Scheme != Uri.UriSchemeHttps && (regional || uri.Scheme != Uri.UriSchemeHttp)) || !string.IsNullOrEmpty(uri.Query)))
            errors["endpoint"] = [regional ? "Enter a region code such as eu-west-1, or an https address." : "The endpoint must be an http(s) URL without a query string."];
        if (mode != "live" || errors.ContainsKey("provider")) return errors;

        // Live mode needs everything the worker will use.
        if (model.Length == 0) errors.TryAdd("model", [provider == ModelRequests.AzureOpenAi ? "Enter the deployment name." : "Enter a model name."]);
        switch (provider)
        {
            case ModelRequests.AzureOpenAi:
                if (endpoint is null) errors.TryAdd("endpoint", ["Enter the Azure OpenAI resource URL, for example https://my-resource.openai.azure.com."]);
                if (apiVersion is null || !ApiVersion().IsMatch(apiVersion)) errors["apiVersion"] = ["Enter an API version such as 2024-10-21."];
                if (!keyAfterSave) errors["apiKey"] = ["Azure OpenAI needs an API key."];
                break;
            case ModelRequests.Anthropic:
                if (!keyAfterSave) errors["apiKey"] = ["Anthropic needs an API key."];
                break;
            case ModelRequests.Bedrock:
                if (endpoint is null) errors.TryAdd("endpoint", ["Enter the AWS region, for example us-east-1."]);
                if (!keyAfterSave) errors.TryAdd("apiKey", ["Amazon Bedrock needs a Bedrock API key."]);
                break;
            case ModelRequests.Vertex:
                if (!keyAfterSave) errors.TryAdd("apiKey", ["Google Vertex AI needs a service account key (JSON)."]);
                break;
            default:
                // Local servers (Ollama, vLLM, LM Studio) usually need no key; OpenAI itself always does.
                var host = endpoint is not null && Uri.TryCreate(endpoint, UriKind.Absolute, out var u) ? u.Host : "api.openai.com";
                if (!keyAfterSave && host.Equals("api.openai.com", StringComparison.OrdinalIgnoreCase))
                    errors["apiKey"] = ["OpenAI needs an API key. Only servers at another endpoint, such as a local one, may run without a key."];
                break;
        }
        return errors;
    }

    private static ModelSettingsDto ToDto(ModelSettings? s, IConfiguration c, SecretProtector protector)
    {
        var env = new EnvironmentModelDto(EnvironmentMode(c), c["HAUNTOPS_MODEL_PROVIDER"] is { Length: > 0 } p ? p : ModelRequests.OpenAiCompatible,
            c["HAUNTOPS_MODEL_NAME"] is { Length: > 0 } m ? m : null, c["HAUNTOPS_MODEL_ENDPOINT"] is { Length: > 0 } e ? e : null,
            string.IsNullOrEmpty(c["HAUNTOPS_MODEL_API_KEY"]) ? null : true);
        return s is null
            ? new("environment", env.Mode, env.Provider, env.Model, env.Endpoint, null, env.KeyConfigured ?? false, null, null, null, null, null,
                protector.IsConfigured, protector.Problem, env, [], null, null)
            : new("database", s.Mode, s.Provider, s.Model.Length == 0 ? null : s.Model, s.Endpoint, s.ApiVersion, s.SecretCiphertext is not null,
                s.SecretHint, s.Status, s.LastCheckResult, s.LastCheckedAt, s.UpdatedAt, protector.IsConfigured, protector.Problem, env,
                s.FallbackProfileIds, s.InputPricePerMillion, s.OutputPricePerMillion);
    }

    [GeneratedRegex(@"^[A-Za-z0-9._\-:/@]+$")]
    private static partial Regex ModelName();

    [GeneratedRegex(@"^\d{4}-\d{2}-\d{2}(-preview)?$")]
    private static partial Regex ApiVersion();
}
