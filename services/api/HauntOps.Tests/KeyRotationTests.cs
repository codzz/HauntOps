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
}
