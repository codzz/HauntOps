using System.Net.Sockets;
using HauntOps.Api.Auth;
using HauntOps.Api.Email;
using HauntOps.Domain;
using MailKit.Net.Smtp;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace HauntOps.Tests;

/// <summary>The queue behind "forgot password": bounded, one entry per address, and a worker that outlives failures.</summary>
[Collection("postgres")]
public class PasswordResetSenderTests(PostgresFixture fixture)
{
    private readonly RecordingLoggerProvider _logs = new();

    private ILogger<T> Logger<T>() => new LoggerFactory([_logs]).CreateLogger<T>();

    private static async Task<List<string>> TakeAsync(PasswordResetQueue queue, int count)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var taken = new List<string>();
        if (count == 0) return taken;
        await foreach (var address in queue.ReadAllAsync(deadline.Token))
        {
            taken.Add(address);
            if (taken.Count == count) break;
        }
        return taken;
    }

    [Fact]
    public async Task An_address_waits_only_once_until_it_is_handled()
    {
        var queue = new PasswordResetQueue(Logger<PasswordResetQueue>());
        for (var i = 0; i < 5; i++) queue.Add("same@example.test");
        queue.Add("other@example.test");
        Assert.Equal(["same@example.test", "other@example.test"], await TakeAsync(queue, 2));

        queue.Add("same@example.test"); // still being handled
        queue.Done("same@example.test");
        queue.Add("same@example.test");
        queue.Add("last@example.test");
        Assert.Equal(["same@example.test", "last@example.test"], await TakeAsync(queue, 2));
    }

    [Fact]
    public async Task A_full_queue_drops_the_request_and_logs_no_address()
    {
        var queue = new PasswordResetQueue(Logger<PasswordResetQueue>());
        for (var i = 0; i < PasswordResetQueue.Capacity; i++) queue.Add($"waiting-{i}@example.test");
        Assert.Empty(_logs.Lines);

        queue.Add("too-late@example.test");
        Assert.DoesNotContain("@", Assert.Single(_logs.Lines));
        Assert.DoesNotContain("too-late@example.test", await TakeAsync(queue, PasswordResetQueue.Capacity));

        queue.Add("too-late@example.test"); // a dropped address can ask again
        Assert.Equal(["too-late@example.test"], await TakeAsync(queue, 1));
    }

    /// <summary>Fails the first time, as when the database is unreachable for a moment.</summary>
    private sealed class FailsOnce(IServiceScopeFactory real) : IServiceScopeFactory
    {
        private int _calls;

        public IServiceScope CreateScope() =>
            Interlocked.Increment(ref _calls) == 1 ? throw new InvalidOperationException("lost@example.test") : real.CreateScope();
    }

    [Fact]
    public async Task A_failed_request_does_not_stop_the_next_one_and_the_worker_stops_cleanly()
    {
        var email = $"after-failure-{Guid.NewGuid():N}@example.test";
        var (_, userId) = await fixture.CreateSignedInClientAsync(email, origin: DataOrigin.Live);
        var queue = new PasswordResetQueue(Logger<PasswordResetQueue>());
        using var worker = new PasswordResetSender(queue, new FailsOnce(fixture.Services.GetRequiredService<IServiceScopeFactory>()), Logger<PasswordResetSender>());
        queue.Add("lost@example.test");
        queue.Add(email);
        await worker.StartAsync(CancellationToken.None);
        await fixture.Email.WaitForAsync(email);
        await worker.StopAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30));

        Assert.True(worker.ExecuteTask!.IsCompletedSuccessfully);
        var line = Assert.Single(_logs.Lines, l => l.StartsWith("Warning", StringComparison.Ordinal));
        Assert.Contains("InvalidOperationException", line);
        Assert.DoesNotContain("lost@example.test", line);
        await using var db = fixture.CreateDbContext();
        var audit = await db.AuditEvents.SingleAsync(a => a.Action == "user.password_reset_requested" && a.TargetId == userId.ToString());
        Assert.Contains(email, audit.Details);
        Assert.Null(audit.ActorId);
    }

    [Fact]
    public async Task Stopping_interrupts_an_email_that_is_being_sent()
    {
        var email = $"stopping-{Guid.NewGuid():N}@example.test";
        await fixture.CreateSignedInClientAsync(email, origin: DataOrigin.Live);
        var sender = new NeverFinishes();
        var services = new ServiceCollection().AddScoped(_ => fixture.CreateDbContext())
            .AddSingleton(fixture.Services.GetRequiredService<EmailSettings>()).AddSingleton<IEmailSender>(sender).BuildServiceProvider();
        await using var _ = services;
        var queue = new PasswordResetQueue(Logger<PasswordResetQueue>());
        using var worker = new PasswordResetSender(queue, services.GetRequiredService<IServiceScopeFactory>(), Logger<PasswordResetSender>());
        queue.Add(email);
        await worker.StartAsync(CancellationToken.None);
        await sender.Started.Task.WaitAsync(TimeSpan.FromSeconds(30));
        await worker.StopAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30));

        Assert.True(worker.ExecuteTask!.IsCompletedSuccessfully);
        Assert.Empty(_logs.Lines);
    }

    private sealed class NeverFinishes : IEmailSender
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task SendAsync(EmailMessage message, CancellationToken ct)
        {
            Started.TrySetResult();
            return Task.Delay(Timeout.Infinite, ct);
        }
    }

    [Fact]
    public void A_failure_is_described_by_type_and_code_only()
    {
        const string remote = "550 no such user\nforged line";
        Assert.Equal("MailKit.Net.Smtp.SmtpCommandException (MessageNotAccepted, SMTP status 552)",
            FailureText.Describe(new SmtpCommandException(SmtpErrorCode.MessageNotAccepted, SmtpStatusCode.ExceededStorageAllocation, remote)));
        Assert.Equal("System.IO.IOException, caused by System.Net.Sockets.SocketException (ConnectionRefused)",
            FailureText.Describe(new IOException(remote, new SocketException((int)SocketError.ConnectionRefused))));
        Assert.Equal("MailKit.Security.AuthenticationException", FailureText.Describe(new MailKit.Security.AuthenticationException(remote)));
        Assert.Equal("Slack answered HTTP 500.", FailureText.Describe(new DeliveryException("Slack answered HTTP 500.")));
    }

    [Fact]
    public void A_failed_email_names_the_mail_server_settings_and_what_to_check()
    {
        const string remote = "text from the server";
        var starttls = new EmailSettings { Host = "smtp.example.test", Port = 587, From = "a@example.test" };
        var tls = new EmailSettings { Host = "smtp.example.test", Port = 465, ImplicitTls = true, From = "a@example.test" };
        var noStartTls = FailureText.DescribeEmail(new NotSupportedException(remote), starttls);
        var badCertificate = FailureText.DescribeEmail(new MailKit.Security.SslHandshakeException(remote), tls);
        var silent = FailureText.DescribeEmail(new TimeoutException(remote), starttls);

        Assert.Contains("STARTTLS", noStartTls);
        Assert.EndsWith("Mail server: smtp.example.test:587, starttls.", noStartTls);
        Assert.Contains("certificate", badCertificate);
        Assert.EndsWith("Mail server: smtp.example.test:465, tls.", badCertificate);
        Assert.Contains("did not answer in time", silent);
        Assert.All(new[] { noStartTls, badCertificate, silent }, text => Assert.DoesNotContain(remote, text));
        Assert.Equal("Email is off.", FailureText.DescribeEmail(new DeliveryException("Email is off."), starttls));
    }
}
