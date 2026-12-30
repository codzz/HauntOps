using System.Security.Claims;
using HauntOps.Api.Approvals;
using HauntOps.Api.Email;
using HauntOps.Domain;
using HauntOps.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace HauntOps.Api.Auth;

public record ChangeEmailRequest(string? NewEmail, string? CurrentPassword);

/// <summary>
/// A user changes their own email. With SMTP the new address confirms by link and the old address is told; without it
/// the change happens at once (the current password is still required).
/// </summary>
public static class EmailChangeEndpoints
{
    public const string ConfirmPath = "/confirm-email";

    public static void MapEmailChangeEndpoints(this WebApplication app)
    {
        app.MapPost("/api/v1/auth/email", async (ChangeEmailRequest request, ClaimsPrincipal principal, HttpContext http, HauntOpsDbContext db,
            IPasswordHasher<User> hasher, EmailSettings email, OidcSettings oidc, LoginThrottle throttle, IEmailSender sender,
            ILogger<ChangeEmailRequest> logger, CancellationToken ct) =>
        {
            var user = await db.Users.FirstOrDefaultAsync(u => u.Id == principal.GetUserId(), ct);
            if (user is null) return Results.Unauthorized();
            if (user.Origin == DataOrigin.Demo)
                return Results.Problem("The demo account cannot be changed.", statusCode: StatusCodes.Status400BadRequest);
            if (string.IsNullOrEmpty(user.PasswordHash))
                return Results.Problem("This account signs in with single sign-on; its email comes from there.", statusCode: StatusCodes.Status400BadRequest);
            // An address nobody confirmed could later be matched to someone else's single sign-on identity, so without
            // email to confirm it, only an administrator changes it.
            if (!email.IsConfigured && oidc.IsEnabled)
                return Results.Problem("With single sign-on on and no email set up, ask an administrator to change your email.",
                    statusCode: StatusCodes.Status409Conflict);
            if (throttle.RetryAfter(user.Email) is not null)
                return Results.Problem("Too many failed attempts for this account. Try again later.", statusCode: StatusCodes.Status429TooManyRequests);
            if (string.IsNullOrEmpty(request.CurrentPassword) ||
                hasher.VerifyHashedPassword(user, user.PasswordHash, request.CurrentPassword) == PasswordVerificationResult.Failed)
            {
                throttle.Failed(user.Email);
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["currentPassword"] = ["The current password is not correct."] });
            }
            var newEmail = AccountRules.NormalizeEmail(request.NewEmail);
            if (newEmail is null)
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["newEmail"] = ["A valid email address is required."] });
            if (newEmail == user.Email)
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["newEmail"] = ["This is already your email."] });
            if (await db.Users.AnyAsync(u => u.Email == newEmail, ct))
                return Results.Problem("Another account uses this email.", statusCode: StatusCodes.Status409Conflict);

            if (!email.IsConfigured)
            {
                var previous = user.Email;
                user.Email = newEmail;
                user.SessionStamp = Guid.NewGuid().ToString("N"); // other sessions end; this one gets a fresh cookie below
                Audit.Record(db, principal, null, "user.email_changed", "user", user.Id, new { from = previous, to = newEmail });
                var saved = await SaveEmailAsync(db, user, ct);
                // A fresh cookie, so this session continues and its audit entries name the new address.
                if (saved is Microsoft.AspNetCore.Http.HttpResults.Ok<UserDto>) await AuthEndpoints.SignInAsync(http, user);
                return saved;
            }

            // Only the newest link works, and only while the password and sessions stay as they are now.
            await AccountTokens.RevokePendingAsync(db, AccountTokenPurpose.EmailChange, user.Id, ct);
            var (_, raw) = AccountTokens.Issue(db, AccountTokenPurpose.EmailChange, user.Id, newEmail,
                AccountTokens.StampPayload(user.SessionStamp), AccountTokens.EmailChangeLifetime, user.Id);
            Audit.Record(db, principal, null, "user.email_change_requested", "user", user.Id, new { to = newEmail });
            await db.SaveChangesAsync(ct);
            var link = AccountLinks.Build(email.PublicUrl, ConfirmPath, raw);
            await RecoveryEndpoints.TrySendAsync(sender, email, logger, "email change confirmation", user.Id, new EmailMessage(newEmail, "Confirm your new HauntOps email",
                $"""
                Hello {user.DisplayName},

                To use this address for your HauntOps account, open this link within 24 hours:

                {link ?? "(no link: HAUNTOPS_PUBLIC_URL is not set on this installation; ask your administrator)"}

                If you did not ask for this, ignore this email.
                """), ct);
            await RecoveryEndpoints.TrySendAsync(sender, email, logger, "email change notice", user.Id, new EmailMessage(user.Email, "Your HauntOps email is being changed",
                $"""
                Hello {user.DisplayName},

                Someone signed in to your HauntOps account asked to change its email to {newEmail}. It changes once that address confirms.
                If this was not you, change your password and tell your administrator.
                """), ct);
            return Results.Accepted(value: new { pending = true });
        }).RequireAuthorization().RequireRateLimiting("auth");

        // Anonymous: the link may be opened on another device. The token is the proof.
        app.MapPost("/api/v1/auth/email/confirm", async (TokenRequest request, HauntOpsDbContext db, HauntOps.Api.Realtime.ConnectionRegistry connections,
            CancellationToken ct) =>
        {
            var token = await AccountTokens.RedeemAsync(db, AccountTokenPurpose.EmailChange, request.Token, ct);
            var user = token?.UserId is { } id ? await db.Users.FirstOrDefaultAsync(u => u.Id == id, ct) : null;
            if (token is null || user is null || user.IsDisabled || AccountTokens.StampOf(token) != user.SessionStamp)
                return Results.Problem("This link is no longer valid. Ask for a new one.", statusCode: StatusCodes.Status400BadRequest);
            if (await db.Users.AnyAsync(u => u.Email == token.Email && u.Id != user.Id, ct))
                return Results.Problem("Another account uses this email now.", statusCode: StatusCodes.Status409Conflict);
            var previous = user.Email;
            user.Email = token.Email;
            // Sessions signed in under the old address end; the person signs in again with the new one.
            user.SessionStamp = Guid.NewGuid().ToString("N");
            Audit.Record(db, null, null, "user.email_changed", "user", user.Id, new { from = previous, to = token.Email });
            var result = await SaveEmailAsync(db, user, ct);
            if (result is Microsoft.AspNetCore.Http.HttpResults.Ok<UserDto>) connections.CloseUser(user.Id);
            return result;
        }).RequireRateLimiting("auth");
    }

    private static async Task<IResult> SaveEmailAsync(HauntOpsDbContext db, User user, CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException { SqlState: Npgsql.PostgresErrorCodes.UniqueViolation })
        {
            return Results.Problem("Another account uses this email.", statusCode: StatusCodes.Status409Conflict);
        }
        return Results.Ok(AuthEndpoints.ToDto(user));
    }
}
