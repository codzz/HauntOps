using System.Net;
using System.Net.Http.Json;
using HauntOps.Api.Auth;
using HauntOps.Api.Integrations;
using HauntOps.Api.Ingestion;
using HauntOps.Api.Models;
using HauntOps.Api.Security;
using HauntOps.Domain;
using HauntOps.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HauntOps.Tests;

/// <summary>Rotating HAUNTOPS_ENCRYPTION_KEY: credentials stored with the previous key are re-encrypted with the new one.</summary>
[Collection("postgres")]
public class KeyRotationTests(PostgresFixture fixture)
{
    [Fact]
    public async Task Credentials_readable_with_the_previous_key_are_re_encrypted_with_the_current_key()
    {
        var current = fixture.Services.GetRequiredService<SecretProtector>();
        var previous = SecretProtector.FromConfiguration(Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32)));
        var (_, ownerId) = await fixture.CreateSignedInClientAsync();
        var projectId = Guid.NewGuid();
        var integration = new Integration
        {
            Id = Guid.NewGuid(), ProjectId = projectId, Kind = IntegrationKind.Slack, Config = "{}", CreatedBy = ownerId,
            CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow, Status = IntegrationStatus.NotTested
        };
        integration.SecretCiphertext = previous.Protect("https://hooks.slack.com/services/T/ROTATE/test-only", IntegrationEndpoints.AssociatedData(integration));
        await using (var db = fixture.CreateDbContext())
        {
            db.Projects.Add(new Project { Id = projectId, Name = "Key rotation", CreatedAt = DateTimeOffset.UtcNow });
            db.Integrations.Add(integration);
            db.WebhookSecrets.Add(new WebhookSecret
            {
                ProjectId = projectId, Ciphertext = previous.Protect("webhook-secret-test", IngestionCredentials.WebhookAssociatedData(projectId)),
                Hint = "••••test", CreatedAt = DateTimeOffset.UtcNow
            });
            await db.ModelSettings.ExecuteDeleteAsync();
            db.ModelSettings.Add(new ModelSettings { Mode = "live", Model = "m", SecretCiphertext = previous.Protect("model-key-test", ModelEndpoints.AssociatedData), UpdatedAt = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync();
        }
        try
        {
            await using var run = fixture.CreateDbContext();
            var result = await KeyRotation.ReencryptAsync(run, current, previous, CancellationToken.None);
            Assert.True(result.Reencrypted >= 3);

            await using var check = fixture.CreateDbContext();
            var stored = await check.Integrations.SingleAsync(i => i.Id == integration.Id);
            Assert.Equal("https://hooks.slack.com/services/T/ROTATE/test-only", current.Unprotect(stored.SecretCiphertext!, IntegrationEndpoints.AssociatedData(stored)));
            var webhook = await check.WebhookSecrets.SingleAsync(w => w.ProjectId == projectId);
            Assert.Equal("webhook-secret-test", current.Unprotect(webhook.Ciphertext, IngestionCredentials.WebhookAssociatedData(projectId)));
            var model = await check.ModelSettings.SingleAsync();
            Assert.Equal("model-key-test", current.Unprotect(model.SecretCiphertext!, ModelEndpoints.AssociatedData));

            // Running again finds everything already on the current key.
            await using var again = fixture.CreateDbContext();
            Assert.Equal(0, (await KeyRotation.ReencryptAsync(again, current, previous, CancellationToken.None)).Reencrypted);
        }
        finally
        {
            await using var db = fixture.CreateDbContext();
            await db.ModelSettings.ExecuteDeleteAsync();
            await db.Projects.Where(p => p.Id == projectId).ExecuteDeleteAsync();
        }
    }

    private static SecretProtector NewKey() =>
        SecretProtector.FromConfiguration(Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32)));

    private static ModelProfile NewProfile(SecretProtector key, string secret)
    {
        var profile = new ModelProfile
        {
            Id = Guid.NewGuid(), Name = $"rotation-{Guid.NewGuid():N}", Model = "m", Status = IntegrationStatus.Connected,
            CreatedAt = DateTimeOffset.UtcNow.AddDays(-2), UpdatedAt = DateTimeOffset.UtcNow.AddDays(-1)
        };
        profile.SecretCiphertext = key.Protect(secret, ModelProfileEndpoints.AssociatedData(profile.Id));
        return profile;
    }

    private static User NewUser(SecretProtector key, byte[] secret)
    {
        var id = Guid.NewGuid();
        var user = new User { Id = id, Email = $"rotation-{id:N}@example.test", DisplayName = "Rotation", CreatedAt = DateTimeOffset.UtcNow };
        user.TotpSecret = key.Protect(Convert.ToBase64String(secret), MfaEndpoints.SecretAad(user));
        return user;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)] // the setup was started, but not confirmed with a code yet
    public async Task Authenticator_codes_still_work_with_only_the_new_key(bool enabled)
    {
        var current = fixture.Services.GetRequiredService<SecretProtector>(); // the only key the running API has
        var previous = NewKey();
        var secret = Totp.NewSecret();
        var email = $"rotation-{Guid.NewGuid():N}@example.test";
        var (session, userId) = await fixture.CreateSignedInClientAsync(email, false, DataOrigin.Live);
        string stamp;
        await using (var db = fixture.CreateDbContext())
        {
            var user = await db.Users.SingleAsync(u => u.Id == userId);
            user.TotpSecret = previous.Protect(Convert.ToBase64String(secret), MfaEndpoints.SecretAad(user));
            user.TotpEnabledAt = enabled ? DateTimeOffset.UtcNow : null;
            user.RecoveryCodeHashes = enabled ? ["unused-code-hash"] : [];
            stamp = user.SessionStamp;
            await db.SaveChangesAsync();
        }

        await using (var run = fixture.CreateDbContext())
            await KeyRotation.ReencryptAsync(run, current, previous, CancellationToken.None);

        // Nothing else about the account changed: the open session goes on and two-step sign-in is as it was.
        Assert.Equal(HttpStatusCode.OK, (await session.GetAsync("/api/v1/auth/me")).StatusCode);
        await using (var check = fixture.CreateDbContext())
        {
            var user = await check.Users.SingleAsync(u => u.Id == userId);
            Assert.Equal(stamp, user.SessionStamp);
            Assert.Equal(enabled, user.TotpEnabledAt is not null);
            Assert.Equal(0, user.TotpLastStep);
            Assert.Equal(enabled ? 1 : 0, user.RecoveryCodeHashes.Count);
        }

        var code = Totp.Compute(secret, DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 30);
        HttpResponseMessage response;
        if (enabled)
        {
            var client = fixture.CreateClient();
            (await client.PostAsJsonAsync("/api/v1/auth/login", new { email, password = PostgresFixture.TestPassword })).EnsureSuccessStatusCode();
            response = await client.PostAsJsonAsync("/api/v1/auth/login/mfa", new { code });
        }
        else
        {
            response = await session.PostAsJsonAsync("/api/v1/auth/mfa/enable", new { code });
        }
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Model_profile_keys_are_re_encrypted_and_the_profile_is_otherwise_unchanged()
    {
        var current = fixture.Services.GetRequiredService<SecretProtector>();
        var previous = NewKey();
        var profile = NewProfile(previous, "profile-key-test");
        try
        {
            await using (var db = fixture.CreateDbContext())
            {
                db.ModelProfiles.Add(profile);
                await db.SaveChangesAsync();
            }
            DateTimeOffset updatedAt;
            await using (var before = fixture.CreateDbContext())
                updatedAt = (await before.ModelProfiles.SingleAsync(p => p.Id == profile.Id)).UpdatedAt;

            await using (var run = fixture.CreateDbContext())
                await KeyRotation.ReencryptAsync(run, current, previous, CancellationToken.None);

            await using var check = fixture.CreateDbContext();
            var stored = await check.ModelProfiles.SingleAsync(p => p.Id == profile.Id);
            Assert.Equal("profile-key-test", current.Unprotect(stored.SecretCiphertext!, ModelProfileEndpoints.AssociatedData(stored.Id)));
            Assert.Equal(updatedAt, stored.UpdatedAt);
            Assert.Equal(IntegrationStatus.Connected, stored.Status);
        }
        finally
        {
            await using var db = fixture.CreateDbContext();
            await db.ModelProfiles.Where(p => p.Id == profile.Id).ExecuteDeleteAsync();
        }
    }

    [Fact]
    public async Task Unreadable_values_are_counted_left_as_they_are_and_do_not_stop_the_others()
    {
        var current = fixture.Services.GetRequiredService<SecretProtector>();
        var previous = NewKey();
        var lost = NewKey();
        var secret = Totp.NewSecret();
        User[] users = [NewUser(lost, secret), NewUser(previous, secret), NewUser(current, secret)];
        ModelProfile[] profiles = [NewProfile(lost, "lost"), NewProfile(previous, "moved"), NewProfile(lost, "damaged"), NewProfile(current, "current")];
        profiles[2].SecretCiphertext = "v1:not base64!"; // damaged, not only encrypted with another key
        var userIds = users.Select(u => u.Id).ToArray();
        var profileIds = profiles.Select(p => p.Id).ToArray();
        try
        {
            // Other tests share this database, so count from what is already there.
            KeyRotationResult before;
            await using (var baseline = fixture.CreateDbContext())
                before = await KeyRotation.ReencryptAsync(baseline, current, previous, CancellationToken.None);
            await using (var db = fixture.CreateDbContext())
            {
                db.Users.AddRange(users);
                db.ModelProfiles.AddRange(profiles);
                await db.SaveChangesAsync();
            }

            KeyRotationResult result;
            await using (var run = fixture.CreateDbContext())
                result = await KeyRotation.ReencryptAsync(run, current, previous, CancellationToken.None);

            Assert.Equal(before with { Reencrypted = 2, AlreadyCurrent = before.AlreadyCurrent + 2, Unreadable = before.Unreadable + 3 }, result);
            await using var check = fixture.CreateDbContext();
            var storedUsers = await check.Users.Where(u => userIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id);
            var storedProfiles = await check.ModelProfiles.Where(p => profileIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id);
            Assert.Equal(users[0].TotpSecret, storedUsers[users[0].Id].TotpSecret);
            Assert.Equal(Convert.ToBase64String(secret), current.Unprotect(storedUsers[users[1].Id].TotpSecret!, MfaEndpoints.SecretAad(users[1])));
            Assert.Equal(users[2].TotpSecret, storedUsers[users[2].Id].TotpSecret);
            Assert.Equal(profiles[0].SecretCiphertext, storedProfiles[profiles[0].Id].SecretCiphertext);
            Assert.Equal("moved", current.Unprotect(storedProfiles[profiles[1].Id].SecretCiphertext!, ModelProfileEndpoints.AssociatedData(profiles[1].Id)));
            Assert.Equal(profiles[2].SecretCiphertext, storedProfiles[profiles[2].Id].SecretCiphertext);
        }
        finally
        {
            await using var db = fixture.CreateDbContext();
            await db.Users.Where(u => userIds.Contains(u.Id)).ExecuteDeleteAsync();
            await db.ModelProfiles.Where(p => profileIds.Contains(p.Id)).ExecuteDeleteAsync();
        }
    }

    /// <summary>
    /// A new encrypted column must be added to KeyRotation (and tested above) before it is added here. It is recognised by
    /// its name, so keep "Secret" or "Ciphertext" in the names of encrypted columns.
    /// </summary>
    [Fact]
    public void Every_encrypted_column_is_known_to_key_rotation()
    {
        string[] rotated =
        [
            "Integration.SecretCiphertext", "ModelProfile.SecretCiphertext", "ModelSettings.SecretCiphertext", "User.TotpSecret",
            "WebhookSecret.Ciphertext"
        ];
        using var db = fixture.CreateDbContext();
        var encrypted = db.Model.GetEntityTypes()
            .SelectMany(e => e.GetProperties().Select(p => (Entity: e.ClrType.Name, p.Name)))
            .Where(p => (p.Name.Contains("Secret") || p.Name.Contains("Ciphertext")) && !p.Name.EndsWith("Hint"))
            .Select(p => $"{p.Entity}.{p.Name}").Order(StringComparer.Ordinal);
        Assert.Equal(rotated, encrypted);
    }
}
