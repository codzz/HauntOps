using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using HauntOps.Api.Approvals;
using HauntOps.Domain;
using HauntOps.Infrastructure.Persistence;
using HauntOps.Infrastructure.Security;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace HauntOps.Api.Auth;

public record MfaCodeRequest(string? Code);
public record MfaConfirmRequest(string? Password, string? Code);
public record MfaSetupRequest(string? Password);

/// <summary>
/// Two-step sign-in with an authenticator app (RFC 6238) and recovery codes. After a correct password, an account with it
/// on gets only a short "pending" cookie, scoped to the sign-in path and accepted by nothing but the second step.
/// </summary>
public static class MfaEndpoints
{
    public const string PendingScheme = "hauntops-mfa";
    public const string PendingCookie = "hauntops.mfa";
    public const string PendingPath = "/api/v1/auth/login";
    private const string Issuer = "HauntOps";
    private const string SecretPurpose = "user.totp";
    private const int RecoveryCodeCount = 10;

    public static Task StartPendingAsync(HttpContext http, User user)
    {
        var identity = new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, user.Id.ToString()), new Claim(AuthEndpoints.SessionStampClaim, user.SessionStamp)],
            PendingScheme);
        return http.SignInAsync(PendingScheme, new ClaimsPrincipal(identity));
    }

    public static void MapMfaEndpoints(this WebApplication app)
    {
        app.MapPost("/api/v1/auth/login/mfa", async (MfaCodeRequest request, HttpContext http, HauntOpsDbContext db,
            SecretProtector protector, LoginThrottle throttle, CancellationToken ct) =>
        {
            var pending = await http.AuthenticateAsync(PendingScheme);
            var stamp = pending.Principal?.FindFirst(AuthEndpoints.SessionStampClaim)?.Value;
            if (!pending.Succeeded || !Guid.TryParse(pending.Principal!.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var userId))
                return Results.Problem("Sign in with your password first.", statusCode: StatusCodes.Status401Unauthorized);
            var user = await db.Users.FirstOrDefaultAsync(u => u.Id == userId, ct);
            if (user is null || user.SessionStamp != stamp || user.TotpEnabledAt is null || user.IsDisabled)
                return Results.Problem("Sign in with your password first.", statusCode: StatusCodes.Status401Unauthorized);

            if (throttle.RetryAfter(user.Email) is { } wait)
            {
                http.Response.Headers.RetryAfter = ((int)Math.Ceiling(wait.TotalSeconds)).ToString(System.Globalization.CultureInfo.InvariantCulture);
                return Results.Problem("Too many failed sign-in attempts for this account. Try again later.",
                    statusCode: StatusCodes.Status429TooManyRequests);
            }
            var how = await CheckCodeAsync(db, user, request.Code, protector, ct);
            if (how is null)
            {
                throttle.Failed(user.Email);
                Audit.Record(db, null, null, "auth.mfa_failed", "user", user.Id, new { user.Email });
                await db.SaveChangesAsync(ct);
                return Results.Problem("The code is not correct.", statusCode: StatusCodes.Status401Unauthorized);
            }

            throttle.Succeeded(user.Email);
            await http.SignOutAsync(PendingScheme);
            await AuthEndpoints.SignInAsync(http, user);
            Audit.Record(db, null, null, "auth.signed_in", "user", user.Id, new { user.Email, secondStep = how });
            await db.SaveChangesAsync(ct);
            return Results.Ok(AuthEndpoints.ToDto(user));
        }).RequireRateLimiting("auth");

        var mfa = app.MapGroup("/api/v1/auth/mfa").RequireAuthorization().RequireRateLimiting("auth");

        // The password too, so a session left open or stolen cannot enrol its own device and lock the owner out.
        mfa.MapPost("/setup", async (MfaSetupRequest request, ClaimsPrincipal principal, HauntOpsDbContext db, SecretProtector protector,
            IPasswordHasher<User> hasher, LoginThrottle throttle, CancellationToken ct) =>
        {
            var user = await db.Users.FirstOrDefaultAsync(u => u.Id == principal.GetUserId(), ct);
            if (user is null) return Results.Unauthorized();
            if (Refusal(user, protector) is { } refusal) return refusal;
            if (PasswordProblem(user, request.Password, hasher, throttle) is { } problem) return problem;
            if (user.TotpEnabledAt is not null)
                return Results.Problem("Two-step sign-in is already on. Turn it off first to use another device.", statusCode: StatusCodes.Status409Conflict);
            var secret = Totp.NewSecret();
            user.TotpSecret = protector.Protect(Convert.ToBase64String(secret), SecretAad(user));
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { secret = Totp.ToBase32(secret), otpauthUri = Totp.OtpauthUri(Issuer, user.Email, secret) });
        });

        mfa.MapPost("/enable", async (MfaCodeRequest request, ClaimsPrincipal principal, HttpContext http, HauntOpsDbContext db,
            SecretProtector protector, HauntOps.Api.Realtime.ConnectionRegistry connections, CancellationToken ct) =>
        {
            var user = await db.Users.FirstOrDefaultAsync(u => u.Id == principal.GetUserId(), ct);
            if (user is null) return Results.Unauthorized();
            if (Refusal(user, protector) is { } refusal) return refusal;
            if (user.TotpEnabledAt is not null)
                return Results.Problem("Two-step sign-in is already on.", statusCode: StatusCodes.Status409Conflict);
            if (SecretOf(user, protector) is not { } secret)
                return Results.Problem("Start the setup first.", statusCode: StatusCodes.Status400BadRequest);
            if (Totp.Verify(secret, request.Code, DateTimeOffset.UtcNow, 0) is not { } step)
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["code"] = ["The code is not correct. Check the time on your device."] });

            user.TotpEnabledAt = DateTimeOffset.UtcNow;
            user.TotpLastStep = step;
            var codes = NewRecoveryCodes(user);
            // Other sessions end, since they never passed a second step; this one gets a fresh cookie.
            user.SessionStamp = Guid.NewGuid().ToString("N");
            Audit.Record(db, principal, null, "user.mfa_enabled", "user", user.Id, new { user.Email });
            await db.SaveChangesAsync(ct);
            await ApiKeyEndpoints.RevokeAllAsync(db, user.Id, ct);
            connections.CloseUser(user.Id);
            await AuthEndpoints.SignInAsync(http, user);
            return Results.Ok(new { recoveryCodes = codes });
        });

        mfa.MapPost("/disable", async (MfaConfirmRequest request, ClaimsPrincipal principal, HauntOpsDbContext db, SecretProtector protector,
            IPasswordHasher<User> hasher, LoginThrottle throttle, CancellationToken ct) =>
        {
            var user = await db.Users.FirstOrDefaultAsync(u => u.Id == principal.GetUserId(), ct);
            if (user is null) return Results.Unauthorized();
            if (await ConfirmAsync(db, user, request, protector, hasher, throttle, ct) is { } problem) return problem;
            TurnOff(user);
            Audit.Record(db, principal, null, "user.mfa_disabled", "user", user.Id, new { user.Email });
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });

        mfa.MapPost("/recovery-codes", async (MfaConfirmRequest request, ClaimsPrincipal principal, HauntOpsDbContext db,
            SecretProtector protector, IPasswordHasher<User> hasher, LoginThrottle throttle, CancellationToken ct) =>
        {
            var user = await db.Users.FirstOrDefaultAsync(u => u.Id == principal.GetUserId(), ct);
            if (user is null) return Results.Unauthorized();
            if (await ConfirmAsync(db, user, request, protector, hasher, throttle, ct) is { } problem) return problem;
            var codes = NewRecoveryCodes(user);
            Audit.Record(db, principal, null, "user.mfa_recovery_codes_replaced", "user", user.Id, new { user.Email });
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { recoveryCodes = codes });
        });

        app.MapPost("/api/v1/users/{id:guid}/reset-mfa", async (Guid id, ClaimsPrincipal principal, HauntOpsDbContext db, CancellationToken ct) =>
        {
            var user = await db.Users.FirstOrDefaultAsync(u => u.Id == id, ct);
            if (user is null) return Results.NotFound();
            TurnOff(user);
            Audit.Record(db, principal, null, "user.mfa_reset", "user", user.Id, new { user.Email });
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        }).RequireAdmin().RequireRateLimiting("actions");
    }

    private static IResult? Refusal(User user, SecretProtector protector) =>
        user.Origin == DataOrigin.Demo
            ? Results.Problem("The demo account signs in without a password and cannot use two-step sign-in.", statusCode: StatusCodes.Status400BadRequest)
            : string.IsNullOrEmpty(user.PasswordHash)
                ? Results.Problem("This account signs in with single sign-on; two-step sign-in is up to your identity provider.", statusCode: StatusCodes.Status400BadRequest)
                : !protector.IsConfigured
                    ? Results.Problem("Two-step sign-in needs HAUNTOPS_ENCRYPTION_KEY to be set on the server.", statusCode: StatusCodes.Status409Conflict)
                    : null;

    /// <summary>
    /// The password check for changes to two-step sign-in. Wrong passwords count toward the same per-account lock as
    /// sign-in, and a right one does not clear it.
    /// </summary>
    private static IResult? PasswordProblem(User user, string? password, IPasswordHasher<User> hasher, LoginThrottle throttle)
    {
        if (throttle.RetryAfter(user.Email) is not null)
            return Results.Problem("Too many failed attempts for this account. Try again later.", statusCode: StatusCodes.Status429TooManyRequests);
        if (!string.IsNullOrEmpty(password) && !string.IsNullOrEmpty(user.PasswordHash) &&
            hasher.VerifyHashedPassword(user, user.PasswordHash, password) != PasswordVerificationResult.Failed)
            return null;
        throttle.Failed(user.Email);
        return Results.ValidationProblem(new Dictionary<string, string[]> { ["password"] = ["The password is not correct."] });
    }

    /// <summary>Checks the password and a current code (or a recovery code) before changing two-step sign-in.</summary>
    private static async Task<IResult?> ConfirmAsync(HauntOpsDbContext db, User user, MfaConfirmRequest request, SecretProtector protector,
        IPasswordHasher<User> hasher, LoginThrottle throttle, CancellationToken ct)
    {
        if (user.TotpEnabledAt is null)
            return Results.Problem("Two-step sign-in is off.", statusCode: StatusCodes.Status409Conflict);
        if (PasswordProblem(user, request.Password, hasher, throttle) is { } problem) return problem;
        if (await CheckCodeAsync(db, user, request.Code, protector, ct) is null)
        {
            throttle.Failed(user.Email);
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["code"] = ["The code is not correct."] });
        }
        return null;
    }

    /// <summary>
    /// "app" or "recovery code" when the code is right; null otherwise. Its use is recorded with one conditional UPDATE, so
    /// two requests with the same code cannot both pass.
    /// </summary>
    private static async Task<string?> CheckCodeAsync(HauntOpsDbContext db, User user, string? code, SecretProtector protector, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(code) || code.Length > 40) return null;
        if (SecretOf(user, protector) is { } secret && Totp.Verify(secret, code, DateTimeOffset.UtcNow, user.TotpLastStep) is { } step)
        {
            var claimed = await db.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE users SET totp_last_step = {step} WHERE id = {user.Id} AND totp_last_step < {step}", ct);
            return claimed == 1 ? "app" : null;
        }
        var hash = RecoveryHash(code);
        if (!user.RecoveryCodeHashes.Contains(hash)) return null;
        var used = await db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE users SET recovery_code_hashes = array_remove(recovery_code_hashes, {hash}) WHERE id = {user.Id} AND {hash} = ANY(recovery_code_hashes)", ct);
        return used == 1 ? "recovery code" : null;
    }

    private static byte[]? SecretOf(User user, SecretProtector protector)
    {
        if (user.TotpSecret is null || !protector.IsConfigured) return null;
        try
        {
            return Convert.FromBase64String(protector.Unprotect(user.TotpSecret, SecretAad(user)));
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException)
        {
            return null;
        }
    }

    private static void TurnOff(User user)
    {
        user.TotpSecret = null;
        user.TotpEnabledAt = null;
        user.TotpLastStep = 0;
        user.RecoveryCodeHashes = [];
    }

    private static List<string> NewRecoveryCodes(User user)
    {
        const string alphabet = "abcdefghjkmnpqrstuvwxyz23456789";
        var codes = Enumerable.Range(0, RecoveryCodeCount).Select(_ =>
        {
            var chars = Enumerable.Range(0, 10).Select(_ => alphabet[RandomNumberGenerator.GetInt32(alphabet.Length)]).ToArray();
            return $"{new string(chars, 0, 5)}-{new string(chars, 5, 5)}";
        }).ToList();
        user.RecoveryCodeHashes = codes.Select(RecoveryHash).ToList();
        return codes;
    }

    private static string RecoveryHash(string code)
    {
        var normalized = new string(code.Where(char.IsAsciiLetterOrDigit).ToArray()).ToLowerInvariant();
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(normalized)));
    }

    /// <summary>Binds the stored authenticator secret to its account.</summary>
    public static string SecretAad(User user) => $"{SecretPurpose}:{user.Id}";
}
