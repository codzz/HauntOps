using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HauntOps.Api.Notifications;
using HauntOps.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HauntOps.Tests;

/// <summary>
/// Notifications: in the app always, by email when the user opted in, and to the project's Slack when an owner opted in.
/// The API's own dispatcher runs in the background too, so the tests also call it directly and concurrently: every
/// event must still notify each person once. Slack and SMTP are fakes; incident text is test data.
/// </summary>
[Collection("postgres")]
public class NotificationTests(PostgresFixture fixture)
{
    private const string SlackWebhook = "https://hooks.slack.com/services/TESTONLY/TESTONLY/notifications00000000"; // test value only

    private NotificationDispatcher Dispatcher => fixture.Services.GetRequiredService<NotificationDispatcher>();

    private static async Task<JsonElement> Ok(HttpResponseMessage r)
    {
        Assert.True(r.IsSuccessStatusCode, $"{(int)r.StatusCode}: {await r.Content.ReadAsStringAsync()}");
        return r.StatusCode == HttpStatusCode.NoContent ? default : await r.Content.ReadFromJsonAsync<JsonElement>();
    }

    private sealed record Seeded(HttpClient Owner, Guid OwnerId, Guid ProjectId, Guid IncidentId, string OwnerEmail);

    private async Task<Seeded> SeedAsync(string title = "Checkout fails (notification test)")
    {
        var email = $"owner-{Guid.NewGuid():N}@example.test";
        var (owner, ownerId) = await fixture.CreateSignedInClientAsync(email, false, DataOrigin.Live);
        var projectId = (await Ok(await owner.PostAsJsonAsync("/api/v1/projects", new { name = "Notified project" }))).GetProperty("id").GetGuid();
        var incidentId = (await Ok(await owner.PostAsJsonAsync("/api/v1/incidents",
            new { projectId, title, description = "test data", severity = "High" }))).GetProperty("id").GetGuid();
        return new Seeded(owner, ownerId, projectId, incidentId, email);
    }

    /// <summary>What the worker writes when an investigation ends: the job (with who asked) and the event.</summary>
    private async Task FinishInvestigationAsync(Seeded s, Guid requestedBy, string type = "investigation.completed", string? secret = null)
    {
        await using var db = fixture.CreateDbContext();
        var investigation = new Investigation { Id = Guid.NewGuid(), ProjectId = s.ProjectId, IncidentId = s.IncidentId, CreatedAt = DateTimeOffset.UtcNow,
            Status = type == "investigation.completed" ? InvestigationStatus.Completed : InvestigationStatus.Failed };
        db.Investigations.Add(investigation);
        db.InvestigationJobs.Add(new InvestigationJob
        {
            Id = Guid.NewGuid(), ProjectId = s.ProjectId, InvestigationId = investigation.Id, Status = JobStatus.Succeeded, IdempotencyKey = $"test:{Guid.NewGuid():N}",
            Payload = JsonSerializer.Serialize(new { requestedBy }), CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow, AvailableAt = DateTimeOffset.UtcNow
        });
        db.IncidentEvents.Add(new IncidentEvent
        {
            Id = Guid.NewGuid(), ProjectId = s.ProjectId, IncidentId = s.IncidentId, InvestigationId = investigation.Id, Type = type,
            Payload = JsonSerializer.Serialize(new { summary = secret ?? "done" }), CreatedAt = DateTimeOffset.UtcNow
        });
        await db.SaveChangesAsync();
    }

    private async Task RunDispatcherAsync()
    {
        // Three passes at once, as several API instances would run them.
        await Task.WhenAll(Dispatcher.DispatchOnceAsync(CancellationToken.None), Dispatcher.DispatchOnceAsync(CancellationToken.None),
            Dispatcher.DispatchOnceAsync(CancellationToken.None));
        await Task.WhenAll(Dispatcher.DeliverOnceAsync(CancellationToken.None), Dispatcher.DeliverOnceAsync(CancellationToken.None));
    }

    private async Task<List<Notification>> NotificationsAsync(Guid userId, Guid incidentId, int expected)
    {
        var deadline = DateTime.UtcNow.AddSeconds(15);
        List<Notification> rows;
        do
        {
            await RunDispatcherAsync();
            await using var db = fixture.CreateDbContext();
            rows = await db.Notifications.AsNoTracking().Where(n => n.UserId == userId && n.IncidentId == incidentId).ToListAsync();
        } while (rows.Count < expected && DateTime.UtcNow < deadline);
        return rows;
    }

    [Fact]
    public async Task A_finished_investigation_notifies_its_requester_and_the_assignee_once()
    {
        var s = await SeedAsync();
        var (member, memberId) = await fixture.CreateSignedInClientAsync(null, false, DataOrigin.Live);
        await using (var db = fixture.CreateDbContext())
        {
            db.ProjectMembers.Add(new ProjectMember { ProjectId = s.ProjectId, UserId = memberId, Role = ProjectRole.Member });
            (await db.Incidents.SingleAsync(i => i.Id == s.IncidentId)).AssigneeId = memberId;
            await db.SaveChangesAsync();
        }
        await FinishInvestigationAsync(s, s.OwnerId);

        var mine = await NotificationsAsync(s.OwnerId, s.IncidentId, 1);
        var theirs = await NotificationsAsync(memberId, s.IncidentId, 1);
        await RunDispatcherAsync(); // more passes add nothing
        Assert.Single(await NotificationsAsync(s.OwnerId, s.IncidentId, 1));
        Assert.Single(mine);
        Assert.Single(theirs);
        Assert.Equal("investigation.completed", mine[0].Kind);
        Assert.Contains("Checkout fails (notification test)", mine[0].Title);
        Assert.Equal($"/incidents/{s.IncidentId}", mine[0].Link);

        var list = await Ok(await member.GetAsync("/api/v1/notifications"));
        Assert.True(list.GetProperty("unread").GetInt32() >= 1);
        var item = list.GetProperty("items").EnumerateArray().First(n => n.GetProperty("incidentId").GetString() == s.IncidentId.ToString());
        await Ok(await member.PostAsJsonAsync("/api/v1/notifications/read", new { ids = new[] { item.GetProperty("id").GetString() } }));
        var after = await Ok(await member.GetAsync("/api/v1/notifications?unread=true"));
        Assert.DoesNotContain(after.GetProperty("items").EnumerateArray(), n => n.GetProperty("id").GetString() == item.GetProperty("id").GetString());
        // Marking another user's notification read does nothing.
        await Ok(await member.PostAsJsonAsync("/api/v1/notifications/read", new { ids = new[] { mine[0].Id } }));
        await using var check = fixture.CreateDbContext();
        Assert.Null((await check.Notifications.SingleAsync(n => n.Id == mine[0].Id)).ReadAt);
    }

    [Fact]
    public async Task Someone_who_left_the_project_or_was_disabled_gets_nothing()
    {
        var s = await SeedAsync();
        var (_, formerId) = await fixture.CreateSignedInClientAsync(null, false, DataOrigin.Live);
        var (_, disabledId) = await fixture.CreateSignedInClientAsync(null, false, DataOrigin.Live);
        await using (var db = fixture.CreateDbContext())
        {
            db.ProjectMembers.Add(new ProjectMember { ProjectId = s.ProjectId, UserId = disabledId, Role = ProjectRole.Member });
            (await db.Users.SingleAsync(u => u.Id == disabledId)).IsDisabled = true;
            (await db.Incidents.SingleAsync(i => i.Id == s.IncidentId)).AssigneeId = disabledId;
            await db.SaveChangesAsync();
        }
        await FinishInvestigationAsync(s, formerId); // requested by someone no longer in the project
        await NotificationsAsync(s.OwnerId, s.IncidentId, 0);
        await using var check = fixture.CreateDbContext();
        Assert.False(await check.Notifications.AnyAsync(n => n.IncidentId == s.IncidentId && (n.UserId == formerId || n.UserId == disabledId)));
    }

    [Fact]
    public async Task Email_goes_only_to_people_who_asked_for_it_and_an_smtp_failure_does_not_stop_the_rest()
    {
        var s = await SeedAsync();
        var settings = await Ok(await s.Owner.GetAsync("/api/v1/account/notifications"));
        Assert.False(settings.GetProperty("email").GetBoolean());
        Assert.True(settings.GetProperty("emailAvailable").GetBoolean());

        await FinishInvestigationAsync(s, s.OwnerId);
        await NotificationsAsync(s.OwnerId, s.IncidentId, 1);
        Assert.Empty(fixture.Email.To(s.OwnerEmail)); // off by default

        await Ok(await s.Owner.PutAsJsonAsync("/api/v1/account/notifications", new { email = true }));
        await FinishInvestigationAsync(s, s.OwnerId, "investigation.failed");
        await NotificationsAsync(s.OwnerId, s.IncidentId, 2);
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (fixture.Email.To(s.OwnerEmail).Count == 0 && DateTime.UtcNow < deadline) await RunDispatcherAsync();
        var mail = Assert.Single(fixture.Email.To(s.OwnerEmail));
        Assert.Contains("failed", mail.Subject, StringComparison.OrdinalIgnoreCase);
        Assert.Contains($"{PostgresFixture.PublicUrl}/incidents/{s.IncidentId}", mail.Body);

        // An SMTP outage for one person is recorded on their notification; another person's notification still arrives.
        var broken = await SeedAsync("Broken mailbox incident");
        await Ok(await broken.Owner.PutAsJsonAsync("/api/v1/account/notifications", new { email = true }));
        fixture.Email.FailFor(broken.OwnerEmail);
        await FinishInvestigationAsync(broken, broken.OwnerId);
        await FinishInvestigationAsync(s, s.OwnerId);
        await NotificationsAsync(s.OwnerId, s.IncidentId, 3);
        deadline = DateTime.UtcNow.AddSeconds(10);
        while (fixture.Email.To(s.OwnerEmail).Count < 2 && DateTime.UtcNow < deadline) await RunDispatcherAsync();
        Assert.Equal(2, fixture.Email.To(s.OwnerEmail).Count);
        await using var db = fixture.CreateDbContext();
        var failed = await db.NotificationDeliveries.SingleAsync(d => d.ToAddress == broken.OwnerEmail && d.LastError != null && d.SentAt == null);
        Assert.Contains("SmtpException", failed.LastError);
        Assert.DoesNotContain("unavailable", failed.LastError); // the mail server's own text is neither stored nor logged
    }

    [Fact]
    public async Task Slack_gets_one_message_per_event_only_when_an_owner_turned_it_on_and_without_investigation_text()
    {
        var s = await SeedAsync("Slack incident (notification test)");
        Assert.Equal(HttpStatusCode.Conflict, (await s.Owner.PutAsJsonAsync($"/api/v1/projects/{s.ProjectId}/notifications", new { slack = true })).StatusCode);
        await Ok(await s.Owner.PutAsJsonAsync($"/api/v1/projects/{s.ProjectId}/integrations/slack", new { secret = SlackWebhook, channelLabel = "#incidents" }));
        fixture.Http.Respond(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("ok") });

        await FinishInvestigationAsync(s, s.OwnerId);
        await NotificationsAsync(s.OwnerId, s.IncidentId, 1);
        Assert.DoesNotContain(fixture.Http.Requests, r => r.RequestUri!.ToString() == SlackWebhook); // off by default

        await Ok(await s.Owner.PutAsJsonAsync($"/api/v1/projects/{s.ProjectId}/notifications", new { slack = true }));
        await FinishInvestigationAsync(s, s.OwnerId, secret: "SECRET LOG LINE password=hunter2");
        await NotificationsAsync(s.OwnerId, s.IncidentId, 2);
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!fixture.Http.Requests.Any(r => r.RequestUri!.ToString() == SlackWebhook) && DateTime.UtcNow < deadline) await RunDispatcherAsync();
        await RunDispatcherAsync();
        var posts = fixture.Http.Requests.Select((r, i) => (r, i)).Where(x => x.r.RequestUri!.ToString() == SlackWebhook).ToList();
        Assert.Single(posts);
        var body = fixture.Http.Bodies[posts[0].i]!;
        Assert.Contains("Slack incident (notification test)", body);
        Assert.DoesNotContain("hunter2", body);

        var (member, memberId) = await fixture.CreateSignedInClientAsync(null, false, DataOrigin.Live);
        await using (var db = fixture.CreateDbContext())
        {
            db.ProjectMembers.Add(new ProjectMember { ProjectId = s.ProjectId, UserId = memberId, Role = ProjectRole.Member });
            await db.SaveChangesAsync();
        }
        Assert.True((await Ok(await member.GetAsync($"/api/v1/projects/{s.ProjectId}/notifications"))).GetProperty("slack").GetBoolean());
        Assert.Equal(HttpStatusCode.Forbidden, (await member.PutAsJsonAsync($"/api/v1/projects/{s.ProjectId}/notifications", new { slack = false })).StatusCode);
    }

    [Fact]
    public async Task A_proposed_approval_notifies_the_other_owners()
    {
        var s = await SeedAsync();
        var (_, coOwnerId) = await fixture.CreateSignedInClientAsync(null, false, DataOrigin.Live);
        await using (var db = fixture.CreateDbContext())
        {
            db.ProjectMembers.Add(new ProjectMember { ProjectId = s.ProjectId, UserId = coOwnerId, Role = ProjectRole.Owner });
            await db.SaveChangesAsync();
        }
        await Ok(await s.Owner.PostAsJsonAsync($"/api/v1/incidents/{s.IncidentId}/approvals", new { actionType = "slack.notify" }));
        var theirs = await NotificationsAsync(coOwnerId, s.IncidentId, 1);
        Assert.Equal("approval.waiting", Assert.Single(theirs).Kind);
        await using var check = fixture.CreateDbContext();
        Assert.False(await check.Notifications.AnyAsync(n => n.UserId == s.OwnerId && n.IncidentId == s.IncidentId && n.Kind == "approval.waiting"));
    }

    [Fact]
    public async Task An_edit_that_clears_an_approval_tells_the_person_who_gave_it()
    {
        var s = await SeedAsync();
        var (approver, approverId) = await fixture.CreateSignedInClientAsync(null, false, DataOrigin.Live);
        var (_, otherId) = await fixture.CreateSignedInClientAsync(null, false, DataOrigin.Live);
        await using (var db = fixture.CreateDbContext())
        {
            foreach (var id in new[] { approverId, otherId })
                db.ProjectMembers.Add(new ProjectMember { ProjectId = s.ProjectId, UserId = id, Role = ProjectRole.Owner });
            await db.SaveChangesAsync();
        }
        await Ok(await s.Owner.PatchAsJsonAsync($"/api/v1/projects/{s.ProjectId}", new { twoApprovers = true }));
        var approval = (await Ok(await s.Owner.PostAsJsonAsync($"/api/v1/incidents/{s.IncidentId}/approvals", new { actionType = "slack.notify" }))).GetProperty("id").GetGuid();
        await Ok(await approver.PostAsJsonAsync($"/api/v1/approvals/{approval}/approve", new { version = 1 }));
        await Ok(await s.Owner.PatchAsJsonAsync($"/api/v1/approvals/{approval}", new { version = 1, text = "[DEMO DATA] New text" }));
        var theirs = await NotificationsAsync(approverId, s.IncidentId, 2);
        Assert.Contains(theirs, n => n.Title.StartsWith("Approve again"));
        Assert.Single(await NotificationsAsync(otherId, s.IncidentId, 1));
    }

    [Fact]
    public async Task A_job_that_failed_for_good_notifies_administrators_once()
    {
        var s = await SeedAsync("Dead-lettered incident");
        var (_, adminId) = await fixture.CreateSignedInClientAsync(null, true, DataOrigin.Live);
        await RunDispatcherAsync(); // the cursor exists before the job fails
        await using (var db = fixture.CreateDbContext())
        {
            var investigation = new Investigation { Id = Guid.NewGuid(), ProjectId = s.ProjectId, IncidentId = s.IncidentId, CreatedAt = DateTimeOffset.UtcNow };
            db.Investigations.Add(investigation);
            db.InvestigationJobs.Add(new InvestigationJob
            {
                Id = Guid.NewGuid(), ProjectId = s.ProjectId, InvestigationId = investigation.Id, Status = JobStatus.DeadLettered, IdempotencyKey = $"test:{Guid.NewGuid():N}",
                Payload = "{}", CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow.AddSeconds(1), AvailableAt = DateTimeOffset.UtcNow
            });
            await db.SaveChangesAsync();
        }
        var rows = await NotificationsAsync(adminId, s.IncidentId, 1);
        await RunDispatcherAsync();
        Assert.Single(await NotificationsAsync(adminId, s.IncidentId, 1));
        Assert.Equal("job.dead_lettered", rows.Single().Kind);
        Assert.Equal("/settings/operations", rows.Single().Link);
    }

    [Fact]
    public async Task Slack_text_from_an_incident_title_cannot_ping_a_channel_or_hide_a_link()
    {
        var s = await SeedAsync("<!channel> <https://phish.example.test|Reset your password> & more");
        await Ok(await s.Owner.PutAsJsonAsync($"/api/v1/projects/{s.ProjectId}/integrations/slack", new { secret = SlackWebhook, channelLabel = "#incidents" }));
        await Ok(await s.Owner.PutAsJsonAsync($"/api/v1/projects/{s.ProjectId}/notifications", new { slack = true }));
        fixture.Http.Respond(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("ok") });
        await FinishInvestigationAsync(s, s.OwnerId);
        await NotificationsAsync(s.OwnerId, s.IncidentId, 1);
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!fixture.Http.Requests.Any(r => r.RequestUri!.ToString() == SlackWebhook) && DateTime.UtcNow < deadline) await RunDispatcherAsync();
        var index = fixture.Http.Requests.FindIndex(r => r.RequestUri!.ToString() == SlackWebhook);
        var body = fixture.Http.Bodies[index]!;
        var text = JsonDocument.Parse(body).RootElement.GetProperty("text").GetString()!;
        Assert.DoesNotContain("<!channel>", text);
        Assert.DoesNotContain("<https://phish", text);
        Assert.Contains("&lt;!channel&gt;", text);
        Assert.Contains("&amp; more", text);
    }

    [Fact]
    public async Task No_database_lock_is_held_while_an_email_is_being_sent()
    {
        var s = await SeedAsync("Lock check incident");
        await Ok(await s.Owner.PutAsJsonAsync("/api/v1/account/notifications", new { email = true }));
        var lockedDuringSend = new List<bool>();
        fixture.Email.DuringSend = async m =>
        {
            if (!string.Equals(m.To, s.OwnerEmail, StringComparison.OrdinalIgnoreCase)) return;
            await using var db = fixture.CreateDbContext();
            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                // Another connection can lock the row: the sender is not holding a transaction on it while it talks to SMTP.
                await db.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM notification_deliveries WHERE to_address = {m.To} FOR UPDATE NOWAIT");
                lock (lockedDuringSend) lockedDuringSend.Add(false);
            }
            catch (Npgsql.PostgresException ex) when (ex.SqlState == Npgsql.PostgresErrorCodes.LockNotAvailable)
            {
                lock (lockedDuringSend) lockedDuringSend.Add(true);
            }
        };
        try
        {
            await FinishInvestigationAsync(s, s.OwnerId);
            await NotificationsAsync(s.OwnerId, s.IncidentId, 1);
            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (fixture.Email.To(s.OwnerEmail).Count == 0 && DateTime.UtcNow < deadline) await RunDispatcherAsync();
            Assert.Single(fixture.Email.To(s.OwnerEmail));
            Assert.NotEmpty(lockedDuringSend);
            Assert.DoesNotContain(true, lockedDuringSend);
        }
        finally
        {
            fixture.Email.DuringSend = null;
        }
    }
}
