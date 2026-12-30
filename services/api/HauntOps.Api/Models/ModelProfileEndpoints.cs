using System.Security.Claims;
using HauntOps.Api.Approvals;
using HauntOps.Api.Auth;
using HauntOps.Domain;
using HauntOps.Infrastructure.Persistence;
using HauntOps.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;

namespace HauntOps.Api.Models;

/// <summary>ApiKey: a new key (kept when null). Prices are per million tokens; null leaves the cost unknown.</summary>
public record SaveModelProfileRequest(string? Name, string? Provider, string? Model, string? Endpoint, string? ApiVersion, string? ApiKey,
    decimal? InputPricePerMillion, decimal? OutputPricePerMillion);

public record ModelProfileDto(Guid Id, string Name, string Provider, string Model, string? Endpoint, string? ApiVersion, bool KeyConfigured,
    string? KeyHint, decimal? InputPricePerMillion, decimal? OutputPricePerMillion, IntegrationStatus Status, string? LastCheckResult,
    DateTimeOffset? LastCheckedAt, DateTimeOffset UpdatedAt, int ProjectCount, bool IsFallback);

public record ModelProfileName(Guid Id, string Name);
public record SetProjectModelRequest(Guid? ProfileId);

/// <summary>
/// Named models administrators define, for projects' own models and as fallbacks. Project owners choose among them by
/// name and never see endpoints or keys.
/// </summary>
public static class ModelProfileEndpoints
{
    public static string AssociatedData(Guid id) => $"model-profile:{id}";

    public static void MapModelProfileEndpoints(this WebApplication app)
    {
        var admin = app.MapGroup("/api/v1/admin/model/profiles").RequireAdmin();

        admin.MapGet("", async (HauntOpsDbContext db, CancellationToken ct) => Results.Ok(await ListAsync(db, ct)));

        admin.MapPost("", async (SaveModelProfileRequest request, ClaimsPrincipal principal, HauntOpsDbContext db, SecretProtector protector,
            CancellationToken ct) =>
        {
            var profile = new ModelProfile { Id = Guid.NewGuid(), CreatedAt = DateTimeOffset.UtcNow };
            return await SaveAsync(db, principal, protector, profile, request, isNew: true, ct);
        }).RequireRateLimiting("actions");

        admin.MapPut("/{id:guid}", async (Guid id, SaveModelProfileRequest request, ClaimsPrincipal principal, HauntOpsDbContext db,
            SecretProtector protector, CancellationToken ct) =>
        {
            var profile = await db.ModelProfiles.FirstOrDefaultAsync(p => p.Id == id, ct);
            return profile is null ? Results.NotFound() : await SaveAsync(db, principal, protector, profile, request, isNew: false, ct);
        }).RequireRateLimiting("actions");

        admin.MapDelete("/{id:guid}", async (Guid id, ClaimsPrincipal principal, HauntOpsDbContext db, CancellationToken ct) =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var profile = await db.ModelProfiles.FirstOrDefaultAsync(p => p.Id == id, ct);
            if (profile is null) return Results.NotFound();
            // Projects using it go back to the installation model (the foreign key sets null); it leaves the fallbacks.
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE model_settings SET fallback_profile_ids = array_remove(fallback_profile_ids, {id})", ct);
            db.ModelProfiles.Remove(profile);
            Audit.Record(db, principal, null, "model_profile.deleted", "model_profile", id, new { profile.Name });
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return Results.NoContent();
        }).RequireRateLimiting("actions");

        admin.MapPost("/{id:guid}/test", async (Guid id, ClaimsPrincipal principal, HauntOpsDbContext db, SecretProtector protector,
            ModelConnectionTester tester, CancellationToken ct) =>
        {
            var profile = await db.ModelProfiles.FirstOrDefaultAsync(p => p.Id == id, ct);
            if (profile is null) return Results.NotFound();
            string? key = null;
            if (profile.SecretCiphertext is not null)
            {
                try
                {
                    key = protector.Unprotect(profile.SecretCiphertext, AssociatedData(profile.Id));
                }
                catch (Exception ex) when (ex is System.Security.Cryptography.CryptographicException or InvalidOperationException)
                {
                    return Results.Problem("The stored key cannot be decrypted with the current HAUNTOPS_ENCRYPTION_KEY. Save the key again.",
                        statusCode: StatusCodes.Status409Conflict);
                }
            }
            var result = await tester.TestAsync(profile, key, ct);
            profile.Status = result.Status;
            profile.LastCheckResult = result.Message;
            profile.LastCheckedAt = DateTimeOffset.UtcNow;
            Audit.Record(db, principal, null, "model_profile.tested", "model_profile", id, new { status = result.Status.ToString(), result = result.Message });
            await db.SaveChangesAsync(ct);
            return Results.Ok((await ListAsync(db, ct)).Single(p => p.Id == id));
        }).RequireRateLimiting("actions");

        // Names only, for project owners choosing a model.
        app.MapGet("/api/v1/model/profiles", async (HauntOpsDbContext db, CancellationToken ct) =>
            Results.Ok(await db.ModelProfiles.OrderBy(p => p.Name).Select(p => new ModelProfileName(p.Id, p.Name)).ToListAsync(ct)))
            .RequireAuthorization();

        app.MapPut("/api/v1/projects/{id:guid}/model", async (Guid id, SetProjectModelRequest request, ClaimsPrincipal principal,
            HauntOpsDbContext db, CancellationToken ct) =>
        {
            var userId = principal.GetUserId();
            var role = await db.ProjectMembers.Where(m => m.ProjectId == id && m.UserId == userId).Select(m => (ProjectRole?)m.Role).FirstOrDefaultAsync(ct);
            if (role is null) return Results.NotFound();
            if (role != ProjectRole.Owner) return Results.Problem("Only project owners choose the project's model.", statusCode: StatusCodes.Status403Forbidden);
            string? name = null;
            if (request.ProfileId is { } profileId)
            {
                name = await db.ModelProfiles.Where(p => p.Id == profileId).Select(p => p.Name).FirstOrDefaultAsync(ct);
                if (name is null)
                    return Results.ValidationProblem(new Dictionary<string, string[]> { ["profileId"] = ["This model no longer exists. Reload and choose again."] });
            }
            var project = await db.Projects.SingleAsync(p => p.Id == id, ct);
            if (project.ModelProfileId != request.ProfileId)
            {
                project.ModelProfileId = request.ProfileId;
                Audit.Record(db, principal, id, "project.model_changed", "project", id, new { model = name ?? "installation model" });
                await db.SaveChangesAsync(ct);
            }
            return Results.Ok(new { modelProfileId = project.ModelProfileId, modelProfileName = name });
        }).RequireAuthorization().RequireRateLimiting("actions");
    }

    private static async Task<IResult> SaveAsync(HauntOpsDbContext db, ClaimsPrincipal principal, SecretProtector protector, ModelProfile p,
        SaveModelProfileRequest request, bool isNew, CancellationToken ct)
    {
        var name = request.Name?.Trim() ?? "";
        var provider = ModelEndpoints.Clean(request.Provider)?.ToLowerInvariant() ?? p.Provider;
        var model = request.Model?.Trim() ?? p.Model;
        var endpoint = request.Endpoint is null ? p.Endpoint : ModelEndpoints.Clean(request.Endpoint)?.TrimEnd('/');
        var apiVersion = request.ApiVersion is null ? p.ApiVersion : ModelEndpoints.Clean(request.ApiVersion);
        var newKey = provider == ModelRequests.Vertex ? (string.IsNullOrWhiteSpace(request.ApiKey) ? null : request.ApiKey.Trim()) : ModelEndpoints.Clean(request.ApiKey);
        // A stored key belongs to the server it was entered for: after a change it is never sent to the new one (a Vertex
        // service account would otherwise go out as a bearer token). A new key is needed, or none for a keyless server.
        var dropKey = !isNew && newKey is null && !ModelRequests.SameServer(p, provider, endpoint);
        var keyAfterSave = newKey is not null || (!dropKey && p.SecretCiphertext is not null);

        var errors = ModelEndpoints.Validate("live", provider, model, endpoint, apiVersion, newKey, keyAfterSave);
        if (name.Length is 0 or > 100) errors["name"] = ["Enter a name of at most 100 characters."];
        ModelEndpoints.ValidatePrices(errors, request.InputPricePerMillion, request.OutputPricePerMillion);
        if (errors.Count > 0) return Results.ValidationProblem(errors);
        if (newKey is not null && !protector.IsConfigured) return Results.Problem(protector.Problem, statusCode: StatusCodes.Status409Conflict);
        if (await db.ModelProfiles.AnyAsync(x => x.Name == name && x.Id != p.Id, ct))
            return Results.Problem("Another model has this name.", statusCode: StatusCodes.Status409Conflict);

        p.Name = name;
        p.Provider = provider;
        p.Model = model;
        p.Endpoint = endpoint;
        p.ApiVersion = provider == ModelRequests.AzureOpenAi ? apiVersion : null;
        p.InputPricePerMillion = request.InputPricePerMillion;
        p.OutputPricePerMillion = request.OutputPricePerMillion;
        if (newKey is not null)
        {
            p.SecretCiphertext = protector.Protect(newKey, AssociatedData(p.Id));
            // A service account's last characters are just the closing brace; name the account instead.
            p.SecretHint = provider == ModelRequests.Vertex ? "service account" : SecretProtector.Hint(newKey);
        }
        else if (dropKey)
        {
            p.SecretCiphertext = null;
            p.SecretHint = null;
        }
        p.Status = IntegrationStatus.NotTested;
        p.LastCheckResult = null;
        p.LastCheckedAt = null;
        p.UpdatedBy = principal.GetUserId();
        p.UpdatedAt = DateTimeOffset.UtcNow;
        if (isNew) db.ModelProfiles.Add(p);
        Audit.Record(db, principal, null, isNew ? "model_profile.created" : "model_profile.updated", "model_profile", p.Id,
            new { p.Name, p.Provider, p.Model, p.Endpoint, keyChanged = newKey is not null, p.InputPricePerMillion, p.OutputPricePerMillion });
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException { SqlState: Npgsql.PostgresErrorCodes.UniqueViolation })
        {
            return Results.Problem("Another model has this name.", statusCode: StatusCodes.Status409Conflict);
        }
        var dto = (await ListAsync(db, ct)).Single(x => x.Id == p.Id);
        return isNew ? Results.Created($"/api/v1/admin/model/profiles/{p.Id}", dto) : Results.Ok(dto);
    }

    private static async Task<List<ModelProfileDto>> ListAsync(HauntOpsDbContext db, CancellationToken ct)
    {
        var fallbacks = await db.ModelSettings.Select(s => s.FallbackProfileIds).FirstOrDefaultAsync(ct) ?? [];
        var rows = await db.ModelProfiles.OrderBy(p => p.Name).Select(p => new
        {
            Profile = p,
            Projects = db.Projects.Count(x => x.ModelProfileId == p.Id)
        }).ToListAsync(ct);
        return rows.Select(r => new ModelProfileDto(r.Profile.Id, r.Profile.Name, r.Profile.Provider, r.Profile.Model, r.Profile.Endpoint,
            r.Profile.ApiVersion, r.Profile.SecretCiphertext is not null, r.Profile.SecretHint, r.Profile.InputPricePerMillion,
            r.Profile.OutputPricePerMillion, r.Profile.Status, r.Profile.LastCheckResult, r.Profile.LastCheckedAt, r.Profile.UpdatedAt,
            r.Projects, fallbacks.Contains(r.Profile.Id))).ToList();
    }
}
