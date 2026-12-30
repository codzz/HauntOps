using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using HauntOps.Api.Email;
using HauntOps.Api.Integrations;
using HauntOps.Domain;
using HauntOps.Infrastructure.Persistence;
using HauntOps.Infrastructure.Security;
using Microsoft.EntityFrameworkCore;

namespace HauntOps.Api.Notifications;

/// <summary>
/// Turns events into notifications. A pass, under a row lock on the cursor (so one API instance at a time), reads the
/// incident events after the cursor and the jobs dead-lettered since the last check, writes one in-app notification per
/// person, plus email and Slack deliveries, and moves the cursor, all in one transaction. A delivery pass then sends the
/// deliveries, each claimed with SKIP LOCKED so it goes out once; a failed send is recorded and retried later, and never
/// holds up the in-app notifications.
/// </summary>
public class NotificationDispatcher(IServiceScopeFactory scopes, IConfiguration config, ILogger<NotificationDispatcher> logger) : BackgroundService
{
    public const string InvestigationCompleted = "investigation.completed";
    public const string InvestigationFailed = "investigation.failed";
    public const string ApprovalRequested = "approval.requested";
    public const string ApprovalEdited = "approval.edited";
    public const string ApprovalWaiting = "approval.waiting";
    public const string JobDeadLettered = "job.dead_lettered";
    private const int EventBatch = 500;
    private const int DeliveryBatch = 20;
    private const int MaxDeliveryAttempts = 5;

    private static readonly TimeSpan ClaimFor = TimeSpan.FromMinutes(5);

    // Two independent loops: a slow or failing mail server delays only the delivery loop, never the in-app notifications.
    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        Task.WhenAll(LoopAsync("dispatch", DispatchOnceAsync, stoppingToken), LoopAsync("delivery", DeliverOnceAsync, stoppingToken));

    private async Task LoopAsync(string name, Func<CancellationToken, Task<int>> pass, CancellationToken stoppingToken)
    {
        var interval = TimeSpan.FromMilliseconds(config.GetValue("Notifications:PollIntervalMs", 2000));
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await pass(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Notification {Pass} pass failed; retrying.", name);
            }
            await Task.Delay(interval, stoppingToken).ContinueWith(_ => { }, CancellationToken.None);
        }
    }

    /// <summary>Writes notifications for new events and dead-lettered jobs. Returns how many were written.</summary>
    public async Task<int> DispatchOnceAsync(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<HauntOpsDbContext>();
        var email = scope.ServiceProvider.GetRequiredService<EmailSettings>();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var cursor = await db.NotificationCursors
            .FromSql($"SELECT * FROM notification_cursor WHERE id = {NotificationCursor.SingletonId} FOR UPDATE")
            .FirstOrDefaultAsync(ct);
        if (cursor is null)
        {
            // First run: start from now, so an upgrade does not notify about history.
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO notification_cursor (id, last_sequence, last_job_check)
                VALUES ({NotificationCursor.SingletonId}, COALESCE((SELECT max(sequence) FROM incident_events), 0), {DateTimeOffset.UtcNow})
                ON CONFLICT (id) DO NOTHING
                """, ct);
            await tx.CommitAsync(ct);
            return 0;
        }

        // Events younger than the settle time wait for the next pass: a transaction that took a lower sequence can still
        // be committing, and the cursor must not skip it.
        var settled = DateTimeOffset.UtcNow.AddSeconds(-config.GetValue("Notifications:SettleSeconds", 10));
        var events = await db.IncidentEvents.AsNoTracking()
            .Where(e => e.Sequence > cursor.LastSequence && e.CreatedAt <= settled)
            .OrderBy(e => e.Sequence).Take(EventBatch)
            .Select(e => new { e.Id, e.Sequence, e.Type, e.ProjectId, e.IncidentId, e.InvestigationId, e.Payload })
            .ToListAsync(ct);
        var writer = new Writer(db, email);
        foreach (var e in events)
        {
            if (e.Type is InvestigationCompleted or InvestigationFailed)
                await OnInvestigationEndedAsync(db, writer, e.Id, e.Type, e.ProjectId, e.IncidentId, e.InvestigationId, ct);
            else if (e.Type == ApprovalRequested)
                await OnApprovalRequestedAsync(db, writer, e.Id, e.ProjectId, e.IncidentId, e.Payload, ct);
            else if (e.Type == ApprovalEdited)
                await OnApprovalEditedAsync(db, writer, e.Id, e.ProjectId, e.IncidentId, e.Payload, ct);
        }
        if (events.Count > 0) cursor.LastSequence = events[^1].Sequence;

        var jobs = await db.InvestigationJobs.AsNoTracking()
            .Where(j => j.Status == JobStatus.DeadLettered && j.UpdatedAt > cursor.LastJobCheck)
            .OrderBy(j => j.UpdatedAt).Take(100)
            .Select(j => new { j.Id, j.ProjectId, j.InvestigationId, j.UpdatedAt })
            .ToListAsync(ct);
        foreach (var j in jobs) await OnJobDeadLetteredAsync(db, writer, j.Id, j.ProjectId, j.InvestigationId, ct);
        if (jobs.Count > 0) cursor.LastJobCheck = jobs[^1].UpdatedAt;

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return writer.Written;
    }

    private static async Task OnInvestigationEndedAsync(HauntOpsDbContext db, Writer writer, Guid eventId, string type, Guid projectId, Guid incidentId,
        Guid? investigationId, CancellationToken ct)
    {
        var incident = await db.Incidents.AsNoTracking().Where(i => i.Id == incidentId).Select(i => new { i.Title, i.AssigneeId }).FirstOrDefaultAsync(ct);
        if (incident is null) return;
        var requestedBy = investigationId is null ? null
            : RequestedBy(await db.InvestigationJobs.AsNoTracking().Where(j => j.InvestigationId == investigationId)
                .OrderBy(j => j.CreatedAt).Select(j => j.Payload).FirstOrDefaultAsync(ct));
        var recipients = new[] { requestedBy, incident.AssigneeId }.OfType<Guid>().Distinct().ToList();
        var done = type == InvestigationCompleted;
        await writer.AddAsync(type, projectId, incidentId, await Members(db, projectId, recipients, ct),
            $"Investigation {(done ? "finished" : "failed")}: {incident.Title}",
            done ? "The report is ready." : "The investigation could not finish. Open the incident for details.",
            $"/incidents/{incidentId}", $"event:{eventId}", slack: true, ct);
    }

    private static async Task OnApprovalRequestedAsync(HauntOpsDbContext db, Writer writer, Guid eventId, Guid projectId, Guid incidentId,
        string payload, CancellationToken ct)
    {
        Guid? approvalId = null;
        try
        {
            using var doc = JsonDocument.Parse(payload);
            if (doc.RootElement.TryGetProperty("approvalId", out var v) && v.TryGetGuid(out var g)) approvalId = g;
        }
        catch (JsonException) { }
        if (approvalId is null) return;
        var approval = await db.Approvals.AsNoTracking().Where(a => a.Id == approvalId).Select(a => new { a.RequestedBy, a.Destination, a.RequiredApprovals }).FirstOrDefaultAsync(ct);
        var title = await db.Incidents.AsNoTracking().Where(i => i.Id == incidentId).Select(i => i.Title).FirstOrDefaultAsync(ct);
        if (approval is null || title is null) return;
        var owners = await db.ProjectMembers.AsNoTracking()
            .Where(m => m.ProjectId == projectId && m.Role == ProjectRole.Owner && m.UserId != approval.RequestedBy)
            .Join(db.Users.Where(u => !u.IsDisabled), m => m.UserId, u => u.Id, (m, u) => u.Id).ToListAsync(ct);
        await writer.AddAsync(ApprovalWaiting, projectId, incidentId, owners, $"Approval waiting: {title}",
            $"An action ({approval.Destination}) is waiting for {(approval.RequiredApprovals > 1 ? "two owners' approval" : "an owner's decision")}.", $"/incidents/{incidentId}", $"event:{eventId}", slack: false, ct);
    }

    /// <summary>Tells the people whose approval an edit cleared. Nobody else needs to act again.</summary>
    private static async Task OnApprovalEditedAsync(HauntOpsDbContext db, Writer writer, Guid eventId, Guid projectId, Guid incidentId,
        string payload, CancellationToken ct)
    {
        using var doc = JsonDocument.Parse(payload);
        var cleared = doc.RootElement.GetProperty("clearedApprovals").EnumerateArray().Select(u => u.GetGuid()).ToList();
        var title = await db.Incidents.AsNoTracking().Where(i => i.Id == incidentId).Select(i => i.Title).FirstOrDefaultAsync(ct);
        if (cleared.Count == 0 || title is null) return;
        await writer.AddAsync(ApprovalWaiting, projectId, incidentId, await Members(db, projectId, cleared, ct), $"Approve again: {title}",
            "The text changed after you approved it, so your approval no longer counts.", $"/incidents/{incidentId}", $"event:{eventId}", slack: false, ct);
    }

    private static async Task OnJobDeadLetteredAsync(HauntOpsDbContext db, Writer writer, Guid jobId, Guid projectId, Guid investigationId, CancellationToken ct)
    {
        var incident = await db.Investigations.AsNoTracking().Where(v => v.Id == investigationId)
            .Join(db.Incidents, v => v.IncidentId, i => i.Id, (v, i) => new { i.Id, i.Title }).FirstOrDefaultAsync(ct);
        var admins = await db.Users.AsNoTracking().Where(u => u.IsAdmin && !u.IsDisabled).Select(u => u.Id).ToListAsync(ct);
        await writer.AddAsync(JobDeadLettered, projectId, incident?.Id, admins,
            $"An investigation job used all its attempts{(incident is null ? "" : $": {incident.Title}")}",
            "Retry it from Operations once the cause is fixed.", "/settings/operations", $"job:{jobId}", slack: false, ct);
    }

    /// <summary>The recipients who are still active members of the project.</summary>
    private static Task<List<Guid>> Members(HauntOpsDbContext db, Guid projectId, List<Guid> users, CancellationToken ct) =>
        db.ProjectMembers.AsNoTracking().Where(m => m.ProjectId == projectId && users.Contains(m.UserId))
            .Join(db.Users.Where(u => !u.IsDisabled), m => m.UserId, u => u.Id, (m, u) => u.Id).ToListAsync(ct);

    private static Guid? RequestedBy(string? payload)
    {
        if (payload is null) return null;
        try
        {
            using var doc = JsonDocument.Parse(payload);
            return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("requestedBy", out var v) && v.TryGetGuid(out var g) ? g : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Sends due email and Slack deliveries. Rows are claimed in a short transaction (claimed_until), sent with no
    /// transaction open, and each result is saved on its own, so a slow mail server holds no database locks. A pass that
    /// crashes mid-send leaves its claims to expire, after which another pass sends them: delivery is at least once.
    /// Returns how many were sent.
    /// </summary>
    public async Task<int> DeliverOnceAsync(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<HauntOpsDbContext>();
        List<NotificationDelivery> claimed;
        await using (var tx = await db.Database.BeginTransactionAsync(ct))
        {
            var now = DateTimeOffset.UtcNow;
            claimed = await db.NotificationDeliveries.FromSql($"""
                SELECT * FROM notification_deliveries
                WHERE sent_at IS NULL AND attempts < {MaxDeliveryAttempts}
                  AND (next_attempt_at IS NULL OR next_attempt_at <= {now}) AND (claimed_until IS NULL OR claimed_until < {now})
                ORDER BY created_at
                LIMIT {DeliveryBatch}
                FOR UPDATE SKIP LOCKED
                """).ToListAsync(ct);
            foreach (var d in claimed) d.ClaimedUntil = now + ClaimFor;
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        }

        var sent = 0;
        foreach (var d in claimed)
        {
            try
            {
                if (d.Channel == "email") await SendEmailAsync(scope.ServiceProvider, d, ct);
                else await SendSlackAsync(scope.ServiceProvider, db, d, ct);
                d.SentAt = DateTimeOffset.UtcNow;
                d.LastError = null;
                sent++;
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                d.Attempts++;
                d.NextAttemptAt = DateTimeOffset.UtcNow.AddSeconds(Math.Min(30 * Math.Pow(2, d.Attempts), 3600));
                d.LastError = Trim(d.Channel == "email"
                    ? FailureText.DescribeEmail(ex, scope.ServiceProvider.GetRequiredService<EmailSettings>()) : FailureText.Describe(ex), 500);
                logger.LogWarning("Notification {Channel} delivery {Id} failed (attempt {Attempt}): {Error}", d.Channel, d.Id, d.Attempts, d.LastError);
            }
            d.ClaimedUntil = null;
            await db.SaveChangesAsync(CancellationToken.None); // record the outcome even when stopping
        }
        return sent;
    }

    /// <summary>Slack reads "text" as mrkdwn: escaped, an incident title cannot ping a channel or disguise a link.</summary>
    public static string SlackEscape(string s) => s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");

    private static async Task SendEmailAsync(IServiceProvider services, NotificationDelivery d, CancellationToken ct)
    {
        if (!services.GetRequiredService<EmailSettings>().IsConfigured) throw new DeliveryException("Email is no longer configured.");
        await services.GetRequiredService<IEmailSender>().SendAsync(new EmailMessage(d.ToAddress!, d.Subject, d.Text), ct);
    }

    private static async Task SendSlackAsync(IServiceProvider services, HauntOpsDbContext db, NotificationDelivery d, CancellationToken ct)
    {
        var integration = await db.Integrations.AsNoTracking().FirstOrDefaultAsync(i => i.ProjectId == d.ProjectId && i.Kind == IntegrationKind.Slack, ct)
            ?? throw new DeliveryException("The project has no Slack integration any more.");
        var protector = services.GetRequiredService<SecretProtector>();
        if (integration.SecretCiphertext is null || !protector.IsConfigured) throw new DeliveryException("The Slack webhook cannot be read.");
        string webhook;
        try
        {
            webhook = protector.Unprotect(integration.SecretCiphertext, IntegrationEndpoints.AssociatedData(integration));
        }
        catch (CryptographicException)
        {
            throw new DeliveryException("The stored Slack webhook cannot be decrypted with the current key.");
        }
        using var response = await services.GetRequiredService<IHttpClientFactory>().CreateClient(ConnectionTester.HttpClientName)
            .PostAsJsonAsync(webhook, new { text = d.Text }, ct);
        if (response.StatusCode != HttpStatusCode.OK) throw new DeliveryException($"Slack answered HTTP {(int)response.StatusCode}.");
    }

    private static string Trim(string s, int max) => s.Length <= max ? s : s[..max];

    /// <summary>Writes notifications and their deliveries into the current unit of work.</summary>
    private sealed class Writer(HauntOpsDbContext db, EmailSettings email)
    {
        public int Written { get; private set; }

        public async Task AddAsync(string kind, Guid projectId, Guid? incidentId, List<Guid> recipients, string title, string body, string link,
            string sourceKey, bool slack, CancellationToken ct)
        {
            var projectName = await db.Projects.AsNoTracking().Where(p => p.Id == projectId).Select(p => p.Name).FirstOrDefaultAsync(ct) ?? "a deleted project";
            title = Trim(title, 500);
            body = Trim($"{projectName}: {body}", 1000);
            var absolute = string.IsNullOrWhiteSpace(email.PublicUrl) ? link : email.PublicUrl.TrimEnd('/') + link;
            var already = await db.Notifications.Where(n => n.SourceKey == sourceKey && recipients.Contains(n.UserId)).Select(n => n.UserId).ToListAsync(ct);
            var users = await db.Users.AsNoTracking().Where(u => recipients.Contains(u.Id) && !already.Contains(u.Id))
                .Select(u => new { u.Id, u.Email, u.EmailNotifications }).ToListAsync(ct);
            var now = DateTimeOffset.UtcNow;
            foreach (var u in users)
            {
                var n = new Notification
                {
                    Id = Guid.NewGuid(), UserId = u.Id, ProjectId = projectId, IncidentId = incidentId, Kind = kind, Title = title, Body = body, Link = link,
                    SourceKey = sourceKey, CreatedAt = now
                };
                db.Notifications.Add(n);
                Written++;
                if (u.EmailNotifications && email.IsConfigured)
                    db.NotificationDeliveries.Add(new NotificationDelivery
                    {
                        Id = Guid.NewGuid(), Channel = "email", NotificationId = n.Id, ProjectId = projectId, ToAddress = u.Email, Subject = Trim($"HauntOps: {title}", 500),
                        Text = Trim($"{title}\n\n{body}\n\nOpen it: {absolute}\n\nYou get these emails because you turned them on in HauntOps settings.", 4000),
                        CreatedAt = now
                    });
            }
            if (slack && await db.ProjectNotificationSettings.AnyAsync(s => s.ProjectId == projectId && s.SlackEnabled, ct)
                      && await db.Integrations.AnyAsync(i => i.ProjectId == projectId && i.Kind == IntegrationKind.Slack, ct))
                db.NotificationDeliveries.Add(new NotificationDelivery
                {
                    Id = Guid.NewGuid(), Channel = "slack", ProjectId = projectId, Subject = title,
                    Text = Trim($"{SlackEscape(title)} ({SlackEscape(projectName)}) {absolute}", 4000), CreatedAt = now
                });
        }
    }
}
