using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using HauntOps.Domain;
using MailKit.Net.Smtp;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using MimeKit;

namespace HauntOps.Tests;

/// <summary>
/// Someone without an account must not learn from the time an answer takes whether an email has one. These tests check
/// the work a request does, not how long it takes. Accounts and passwords are test values.
/// </summary>
[Collection("postgres")]
public class AccountDiscoveryTests(PostgresFixture fixture)
{
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(30);

    private static string NewEmail(string name) => $"{name}-{Guid.NewGuid():N}@example.test";

    private async Task<string> AccountAsync(string name)
    {
        var email = NewEmail(name);
        await fixture.CreateSignedInClientAsync(email, origin: DataOrigin.Live);
        return email;
    }

    private Task<HttpResponseMessage> ForgotAsync(string email) =>
        fixture.CreateClient().PostAsJsonAsync("/api/v1/auth/forgot-password", new { email });

    [Fact]
    public async Task Forgot_password_answers_while_the_email_is_still_being_sent_and_sends_repeated_requests_once()
    {
        var email = await AccountAsync("slow-mail");
        var next = await AccountAsync("next-in-line");
        var sending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Email.DuringSend = async m =>
        {
            if (m.To != email) return;
            sending.TrySetResult();
            await release.Task;
        };
        try
        {
            Assert.Equal(HttpStatusCode.Accepted, (await ForgotAsync(email).WaitAsync(Deadline)).StatusCode);
            await sending.Task.WaitAsync(Deadline);
            for (var i = 0; i < 3; i++)
                Assert.Equal(HttpStatusCode.Accepted, (await ForgotAsync(email).WaitAsync(Deadline)).StatusCode);
            Assert.Empty(fixture.Email.To(email));

            release.SetResult();
            await ForgotAsync(next);
            await fixture.Email.WaitForAsync(next); // requests are handled in order, so the earlier ones are done
            Assert.Single(fixture.Email.To(email));
        }
        finally
        {
            release.TrySetResult();
            fixture.Email.DuringSend = null;
        }
    }

    private sealed class CountingHasher : IPasswordHasher<User>
    {
        private readonly PasswordHasher<User> _real = new();
        public ConcurrentQueue<string> Verified { get; } = new();
        public int Hashed;

        public string HashPassword(User user, string password)
        {
            Interlocked.Increment(ref Hashed);
            return _real.HashPassword(user, password);
        }

        public PasswordVerificationResult VerifyHashedPassword(User user, string hashedPassword, string providedPassword)
        {
            Verified.Enqueue(hashedPassword);
            return _real.VerifyHashedPassword(user, hashedPassword, providedPassword);
        }
    }

    // Format, algorithm, iterations and salt length: what decides how long checking a password against this hash takes.
    private static string CostOf(string hash) => Convert.ToHexString(Convert.FromBase64String(hash).AsSpan(0, 13));

    [Fact]
    public async Task A_failed_sign_in_does_the_same_password_work_whether_or_not_the_email_has_an_account()
    {
        var hasher = new CountingHasher();
        await using var factory = fixture.WithWebHostBuilder(b => b.ConfigureTestServices(s => s.AddSingleton<IPasswordHasher<User>>(hasher)));
        var client = factory.CreateClient();
        var known = await AccountAsync("known");
        var withoutPassword = await AccountAsync("single-sign-on");
        await using (var db = fixture.CreateDbContext())
            await db.Users.Where(u => u.Email == withoutPassword).ExecuteUpdateAsync(s => s.SetProperty(u => u.PasswordHash, ""));
        async Task<(int Hashed, string Verified)> FailAsync(string email)
        {
            hasher.Verified.Clear();
            hasher.Hashed = 0;
            var response = await client.PostAsJsonAsync("/api/v1/auth/login", new { email, password = "not-the-password-1" });
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            return (hasher.Hashed, Assert.Single(hasher.Verified));
        }

        await FailAsync(NewEmail("first")); // the hash that stands in for a missing one is made once, on first use
        var wrongPassword = await FailAsync(known);
        Assert.Equal(0, wrongPassword.Hashed);
        foreach (var email in new[] { NewEmail("unknown"), withoutPassword })
        {
            var (hashed, verified) = await FailAsync(email);
            Assert.Equal(0, hashed);
            Assert.NotEqual("", verified);
            Assert.Equal(CostOf(wrongPassword.Verified), CostOf(verified));
        }
    }

    [Fact]
    public async Task A_failed_account_email_is_logged_once_without_the_address_or_the_mail_servers_text()
    {
        const string serverText = "mailbox gone\nwarn: forged line";
        var logs = new RecordingLoggerProvider();
        await using var factory = fixture.WithWebHostBuilder(b => b.ConfigureTestServices(s => s.AddSingleton<ILoggerProvider>(logs)));
        var (admin, _) = await fixture.CreateSignedInClientAsync(NewEmail("inviter"), isAdmin: true, DataOrigin.Live);
        var invited = NewEmail("invited");
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/users/invitations") { Content = JsonContent.Create(new { email = invited }) };
        request.Headers.Add("Cookie", fixture.SessionCookieFor(admin));
        fixture.Email.DuringSend = m => m.To == invited
            ? throw new SmtpCommandException(SmtpErrorCode.RecipientNotAccepted, SmtpStatusCode.MailboxUnavailable,
                new MailboxAddress("", invited), $"{invited} {serverText}")
            : Task.CompletedTask;
        try
        {
            Assert.Equal(HttpStatusCode.Created, (await factory.CreateClient().SendAsync(request)).StatusCode);
        }
        finally
        {
            fixture.Email.DuringSend = null;
        }

        var line = Assert.Single(logs.Lines, l => l.Contains("SmtpCommandException", StringComparison.Ordinal) || l.Contains(invited, StringComparison.Ordinal)
            || l.Contains("mailbox gone", StringComparison.Ordinal));
        Assert.Contains("550", line);
        Assert.Contains("RecipientNotAccepted", line);
        Assert.Contains("smtp.example.test:587, starttls", line);
        Assert.DoesNotContain(invited, line);
        Assert.DoesNotContain("mailbox gone", line);
    }
}
