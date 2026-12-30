using System.Security.Claims;
using HauntOps.Api.Approvals;
using HauntOps.Api.Email;
using HauntOps.Api.Realtime;
using HauntOps.Domain;
using HauntOps.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace HauntOps.Api.Auth;

public record ForgotPasswordRequest(string? Email);
public record ResetPasswordWithTokenRequest(string? Token, string? Password);
public record ResetLinkDto(string? Link, DateTimeOffset ExpiresAt, bool Emailed);

/// <summary>Password reset by email, or by a link an administrator passes on.</summary>
public static class RecoveryEndpoints
{
    public const string ResetPath = "/reset-password";
    private const string InvalidLink = "This link is no longer valid. Ask for a new one.";

    public static void MapRecoveryEndpoints(this WebApplication app)
    {
        var auth = app.MapGroup("/api/v1/auth").RequireRateLimiting("auth");

        // Always 202, whether or not the email has an account, and the account is looked up only after the answer, so
        // neither the answer nor its timing reveals anything. Its own rate limit, so requests for reset emails never use
        // up the sign-in budget.
        app.MapPost("/api/v1/auth/forgot-password", (ForgotPasswordRequest request, EmailSettings email, PasswordResetQueue queue) =>
        {
            if (email.IsConfigured && AccountRules.NormalizeEmail(request.Email) is { } address) queue.Add(address);
            return Results.Accepted();
        }).RequireRateLimiting("recovery");

        auth.MapPost("/reset-password", async (ResetPasswordWithTokenRequest request, HauntOpsDbContext db, IPasswordHasher<User> hasher,
            ConnectionRegistry connections, CancellationToken ct) =>
        {
            if (AccountRules.PasswordError(request.Password) is { } error)
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["password"] = [error] });
            var token = await AccountTokens.RedeemAsync(db, AccountTokenPurpose.PasswordReset, request.Token, ct);
            var user = token?.UserId is { } id ? await db.Users.FirstOrDefaultAsync(u => u.Id == id, ct) : null;
            if (token is null || user is null || !CanReset(user) || AccountTokens.StampOf(token) != user.SessionStamp)
                return Results.Problem(InvalidLink, statusCode: StatusCodes.Status400BadRequest);

            user.PasswordHash = hasher.HashPassword(user, request.Password!);
            user.MustChangePassword = false;
            user.SessionStamp = Guid.NewGuid().ToString("N");
            Audit.Record(db, null, null, "user.password_reset_completed", "user", user.Id, new { user.Email });
            await db.SaveChangesAsync(ct);
            await ApiKeyEndpoints.RevokeAllAsync(db, user.Id, ct);
            connections.CloseUser(user.Id);
            return Results.NoContent();
        });

        // An administrator's link for a user who forgot their password; emailed too when SMTP is configured.
        app.MapPost("/api/v1/users/{id:guid}/reset-link", async (Guid id, ClaimsPrincipal principal, HauntOpsDbContext db,
            EmailSettings email, IEmailSender sender, ILogger<ForgotPasswordRequest> logger, CancellationToken ct) =>
        {
            var user = await db.Users.FirstOrDefaultAsync(u => u.Id == id, ct);
            if (user is null) return Results.NotFound();
            if (user.Origin == DataOrigin.Demo)
                return Results.Problem("The demo account signs in without a password.", statusCode: StatusCodes.Status400BadRequest);
            if (string.IsNullOrEmpty(user.PasswordHash))
                return Results.Problem("This account signs in with single sign-on and has no password.", statusCode: StatusCodes.Status400BadRequest);

            var (token, raw) = IssueReset(db, user, principal.GetUserId());
            var link = AccountLinks.Build(email.PublicUrl, ResetPath, raw);
            Audit.Record(db, principal, null, "user.reset_link_created", "user", user.Id, new { user.Email });
            await db.SaveChangesAsync(ct);
            var emailed = email.IsConfigured && !user.IsDisabled && await TrySendAsync(sender, email, logger, "password reset", user.Id, ResetMessage(user, link), ct);
            return Results.Ok(new ResetLinkDto(link, token.ExpiresAt, emailed));
        }).RequireAdmin().RequireRateLimiting("actions");
    }

    /// <summary>Stores a reset token and emails its link when the address has an account that can be reset; otherwise does nothing.</summary>
    internal static async Task SendResetAsync(HauntOpsDbContext db, EmailSettings email, IEmailSender sender, ILogger logger, string address,
        CancellationToken ct)
    {
        var user = await db.Users.FirstOrDefaultAsync(u => u.Email == address, ct);
        if (user is null || !CanReset(user)) return;

        var (_, raw) = IssueReset(db, user, createdBy: null);
        Audit.Record(db, null, null, "user.password_reset_requested", "user", user.Id, new { user.Email });
        await db.SaveChangesAsync(ct);
        await TrySendAsync(sender, email, logger, "password reset", user.Id, ResetMessage(user, AccountLinks.Build(email.PublicUrl, ResetPath, raw)), ct);
    }

    private static bool CanReset(User user) =>
        user.Origin != DataOrigin.Demo && !user.IsDisabled && !string.IsNullOrEmpty(user.PasswordHash);

    private static (AccountToken Token, string Raw) IssueReset(HauntOpsDbContext db, User user, Guid? createdBy) =>
        AccountTokens.Issue(db, AccountTokenPurpose.PasswordReset, user.Id, user.Email,
            AccountTokens.StampPayload(user.SessionStamp), AccountTokens.ResetLifetime, createdBy);

    private static EmailMessage ResetMessage(User user, string? link) => new(user.Email, "Reset your HauntOps password",
        $"""
        Hello {user.DisplayName},

        Someone asked to reset the password of your HauntOps account. To choose a new password, open this link within an hour:

        {link ?? "(no link: HAUNTOPS_PUBLIC_URL is not set on this installation; ask your administrator)"}

        If you did not ask for this, ignore this email; your password stays the same.
        """);

    /// <summary>
    /// Sends and reports whether it worked. A failure is logged with the user or invitation it was for, never the
    /// address; the caller still answers normally.
    /// </summary>
    public static async Task<bool> TrySendAsync(IEmailSender sender, EmailSettings settings, ILogger logger, string kind, Guid targetId,
        EmailMessage message, CancellationToken ct)
    {
        try
        {
            await sender.SendAsync(message, ct);
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogWarning("Account email ({Kind}) for {TargetId} was not sent: {Error}", kind, targetId, FailureText.DescribeEmail(ex, settings));
            return false;
        }
    }
}
