using System.Security.Cryptography;
using HauntOps.Api.Integrations;
using HauntOps.Api.Ingestion;
using HauntOps.Api.Models;
using HauntOps.Domain;
using HauntOps.Infrastructure.Persistence;
using HauntOps.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;

namespace HauntOps.Api.Security;

public record KeyRotationResult(int Reencrypted, int AlreadyCurrent, int Unreadable);

/// <summary>
/// Changing HAUNTOPS_ENCRYPTION_KEY without losing stored credentials: put the new key in HAUNTOPS_ENCRYPTION_KEY and
/// the old one in HAUNTOPS_ENCRYPTION_KEY_PREVIOUS, then restart. At startup the API re-encrypts every stored credential
/// (integration credentials, webhook signing secrets, the model API key) that the old key can read, with the new key.
/// Afterwards HAUNTOPS_ENCRYPTION_KEY_PREVIOUS can be removed. The worker starts after the API, so it only ever sees
/// the new key's ciphertexts.
/// </summary>
public static class KeyRotation
{
    public const string PreviousKeyVariable = "HAUNTOPS_ENCRYPTION_KEY_PREVIOUS";

    public static async Task<KeyRotationResult> ReencryptAsync(HauntOpsDbContext db, SecretProtector current, SecretProtector previous, CancellationToken ct)
    {
        int reencrypted = 0, current_ = 0, unreadable = 0;
        string? Move(string ciphertext, string associatedData)
        {
            try
            {
                current.Unprotect(ciphertext, associatedData);
                current_++;
                return null; // already the new key
            }
            catch (CryptographicException) { }
            try
            {
                var plain = previous.Unprotect(ciphertext, associatedData);
                reencrypted++;
                return current.Protect(plain, associatedData);
            }
            catch (CryptographicException)
            {
                unreadable++;
                return null;
            }
        }

        foreach (var integration in await db.Integrations.Where(i => i.SecretCiphertext != null).ToListAsync(ct))
            if (Move(integration.SecretCiphertext!, IntegrationEndpoints.AssociatedData(integration)) is { } moved) integration.SecretCiphertext = moved;
        foreach (var secret in await db.WebhookSecrets.ToListAsync(ct))
            if (Move(secret.Ciphertext, IngestionCredentials.WebhookAssociatedData(secret.ProjectId)) is { } moved) secret.Ciphertext = moved;
        foreach (var model in await db.ModelSettings.Where(m => m.SecretCiphertext != null).ToListAsync(ct))
            if (Move(model.SecretCiphertext!, ModelEndpoints.AssociatedData) is { } moved) model.SecretCiphertext = moved;

        if (reencrypted > 0)
        {
            HauntOps.Api.Approvals.Audit.Record(db, null, null, "encryption_key.rotated", "installation", null,
                new { reencrypted, alreadyCurrent = current_, unreadable });
        }
        await db.SaveChangesAsync(ct);
        return new KeyRotationResult(reencrypted, current_, unreadable);
    }

    /// <summary>Runs at startup when both keys are set and valid. Logs counts, never values.</summary>
    public static async Task RunAtStartupAsync(WebApplication app)
    {
        var previousValue = app.Configuration[PreviousKeyVariable];
        if (string.IsNullOrWhiteSpace(previousValue)) return;
        var current = app.Services.GetRequiredService<SecretProtector>();
        var previous = SecretProtector.FromConfiguration(previousValue);
        if (!current.IsConfigured || !previous.IsConfigured)
        {
            app.Logger.LogError("{Variable} is set, but the current or previous encryption key is not a valid key. Nothing was re-encrypted.",
                PreviousKeyVariable);
            return;
        }
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<HauntOpsDbContext>();
        var result = await ReencryptAsync(db, current, previous, CancellationToken.None);
        app.Logger.LogInformation(
            "Encryption key rotation: {Reencrypted} credential(s) re-encrypted with the new key, {Current} already used it, {Unreadable} readable with neither key. "
            + "Remove {Variable} once this shows 0 re-encrypted.", result.Reencrypted, result.AlreadyCurrent, result.Unreadable, PreviousKeyVariable);
    }
}
