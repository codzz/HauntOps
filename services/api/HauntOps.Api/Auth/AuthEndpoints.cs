using System.Security.Claims;
using HauntOps.Api.Approvals;
using HauntOps.Api.Realtime;
using HauntOps.Domain;
using HauntOps.Infrastructure.Persistence;
using HauntOps.Api.Seed;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace HauntOps.Api.Auth;

public record LoginRequest(string? Email, string? Password);

public record UserDto(Guid Id, string Email, string DisplayName, DataOrigin Origin, bool IsAdmin, bool MustChangePassword,
    bool MfaEnabled, bool HasPassword);

public record UpdateProfileRequest(string? DisplayName);

public static class AuthEndpoints
{
    public static void MapAuthEndpoints(this WebApplication app, string profile)
    {
        var group = app.MapGroup("/api/v1");

        // Anonymous: lets the web app know whether to offer the demo sign-in. Exposes no secrets.
        // modelMode says how investigations call models (replay or live); it never reveals whether or which key is set.
        // Settings saved by an administrator win over HAUNTOPS_MODEL_MODE (see Models/ModelEndpoints.cs).
        group.MapGet("/config", async (HauntOps.Infrastructure.Persistence.HauntOpsDbContext db, HauntOps.Api.Email.EmailSettings email,
            OidcSettings oidc, CancellationToken ct) => new
        {
            profile, demoMode = profile == "demo", version = HauntOps.Api.Admin.StatusEndpoints.Version,
            emailEnabled = email.IsConfigured,
            oidc = new { enabled = oidc.IsEnabled, displayName = oidc.IsEnabled ? oidc.DisplayName : null },
            modelMode = await HauntOps.Api.Models.ModelEndpoints.EffectiveModeAsync(db, app.Configuration, ct)
        });

        var auth = group.MapGroup("/auth").RequireRateLimiting("auth");

        auth.MapPost("/login", async (LoginRequest request, HttpContext http, HauntOpsDbContext db,
            IPasswordHasher<User> hasher, DummyPassword dummy, LoginThrottle throttle, CancellationToken ct) =>
        {
            var email = request.Email?.Trim().ToLowerInvariant();
            if (string.IsNullOrEmpty(email) || string.IsNullOrEmpty(request.Password) || email.Length > 320 || request.Password.Length > 1000)
                return Results.Problem("Email and password are required.", statusCode: StatusCodes.Status400BadRequest);

            // Same answer for known and unknown emails, so the lock does not reveal which accounts exist.
            if (throttle.RetryAfter(email) is { } wait)
            {
                http.Response.Headers.RetryAfter = ((int)Math.Ceiling(wait.TotalSeconds)).ToString(System.Globalization.CultureInfo.InvariantCulture);
                return Results.Problem("Too many failed sign-in attempts for this account. Try again later.",
                    statusCode: StatusCodes.Status429TooManyRequests);
            }

            var user = await db.Users.FirstOrDefaultAsync(u => u.Email == email, ct);
            // One password check in every case, so an unknown email, an account without a password (single sign-on) and a
            // wrong password take the same time.
            var hash = string.IsNullOrEmpty(user?.PasswordHash) ? dummy.Hash : user.PasswordHash;
            var result = hasher.VerifyHashedPassword(user ?? new User(), hash, request.Password);
            if (user is null || string.IsNullOrEmpty(user.PasswordHash) || result == PasswordVerificationResult.Failed)
            {
                throttle.Failed(email);
                // Installation-wide audit (no project). The email is recorded as typed; the password never is.
                Audit.Record(db, null, null, "auth.sign_in_failed", "user", user?.Id, new { email });
                await db.SaveChangesAsync(ct);
                return Results.Problem("Invalid email or password.", statusCode: StatusCodes.Status401Unauthorized);
            }

            // With two-step sign-in the failure count is cleared only after the code, so a known password cannot be used
            // to reset the count between code guesses.
            if (user.TotpEnabledAt is null) throttle.Succeeded(email);
            // Checked after the password, so only someone who knows it learns that the account exists but is disabled.
            if (user.IsDisabled)
                return Results.Problem("This account is disabled. Ask an administrator to enable it.", statusCode: StatusCodes.Status403Forbidden);
            if (user.TotpEnabledAt is not null)
            {
                // Only the pending cookie: it reaches nothing but the second step (MfaEndpoints).
                await MfaEndpoints.StartPendingAsync(http, user);
                return Results.Ok(new { mfaRequired = true });
            }
            await SignInAsync(http, user);
            Audit.Record(db, null, null, "auth.signed_in", "user", user.Id, new { user.Email });
            await db.SaveChangesAsync(ct);
            return Results.Ok(ToDto(user));
        });

        // Only exists in the demo profile. Signs in the seeded demo user without a password.
        if (profile == "demo")
        {
            auth.MapPost("/demo-login", async (HttpContext http, HauntOpsDbContext db, CancellationToken ct) =>
            {
                var user = await db.Users.FirstOrDefaultAsync(u => u.Email == DemoSeeder.DemoEmail && u.Origin == DataOrigin.Demo, ct);
                if (user is null)
                    return Results.Problem("The demo user has not been seeded.", statusCode: StatusCodes.Status404NotFound);
                await SignInAsync(http, user);
                return Results.Ok(ToDto(user));
            });
        }

        // Not rate limited: signing out must always work and creates nothing.
        group.MapPost("/auth/logout", async (HttpContext http) =>
        {
            await http.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            return Results.NoContent();
        });

        group.MapGet("/auth/me", async (ClaimsPrincipal principal, HauntOpsDbContext db, CancellationToken ct) =>
        {
            var user = await db.Users.FirstOrDefaultAsync(u => u.Id == principal.GetUserId(), ct);
            return user is null ? Results.Unauthorized() : Results.Ok(ToDto(user));
        }).RequireAuthorization();

        // Ends every session of this user, on every device, including copied cookies, and closes live connections.
        group.MapPost("/auth/logout-everywhere", async (ClaimsPrincipal principal, HttpContext http, HauntOpsDbContext db,
            ConnectionRegistry connections, CancellationToken ct) =>
        {
            var user = await db.Users.FirstOrDefaultAsync(u => u.Id == principal.GetUserId(), ct);
            if (user is null) return Results.Unauthorized();
            user.SessionStamp = Guid.NewGuid().ToString("N");
            Audit.Record(db, principal, null, "auth.signed_out_everywhere", "user", user.Id);
            await db.SaveChangesAsync(ct);
            await ApiKeyEndpoints.RevokeAllAsync(db, user.Id, ct);
            connections.CloseUser(user.Id);
            await http.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            return Results.NoContent();
        }).RequireAuthorization();

        group.MapPatch("/auth/me", async (UpdateProfileRequest request, ClaimsPrincipal principal, HauntOpsDbContext db, CancellationToken ct) =>
        {
            var user = await db.Users.FirstOrDefaultAsync(u => u.Id == principal.GetUserId(), ct);
            if (user is null) return Results.Unauthorized();
            if (user.Origin == DataOrigin.Demo) return Results.Problem("The demo account cannot be changed.", statusCode: StatusCodes.Status400BadRequest);
            if (AccountRules.DisplayNameError(request.DisplayName) is { } error)
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["displayName"] = [error] });
            user.DisplayName = request.DisplayName!.Trim();
            await db.SaveChangesAsync(ct);
            return Results.Ok(ToDto(user));
        }).RequireAuthorization().RequireRateLimiting("actions");
    }

    public const string SessionStampClaim = "hauntops:session-stamp";

    public static UserDto ToDto(User u) => new(u.Id, u.Email, u.DisplayName, u.Origin, u.IsAdmin, u.MustChangePassword,
        u.TotpEnabledAt is not null, !string.IsNullOrEmpty(u.PasswordHash));

    /// <summary>Set on the request when the signed-in account still has a password an administrator chose.</summary>
    public const string MustChangePasswordItem = "hauntops:must-change-password";

    // While a password an administrator chose is in use, only these requests are allowed: the account can see who it
    // is, read the public configuration, change the password and sign out. Everything else answers 403.
    private static readonly (string Method, string Path)[] AllowedWhilePasswordMustChange =
    [
        ("GET", "/api/v1/auth/me"), ("GET", "/api/v1/config"), ("POST", "/api/v1/auth/password"),
        ("POST", "/api/v1/auth/logout"), ("POST", "/api/v1/auth/logout-everywhere"),
    ];

    /// <summary>Runs after authentication: enforces the password change in the API, not only in the web app.</summary>
    public static IApplicationBuilder UseMustChangePassword(this IApplicationBuilder app) => app.Use(async (http, next) =>
    {
        if (http.Items.ContainsKey(MustChangePasswordItem))
        {
            var path = (http.Request.Path.Value ?? "").TrimEnd('/');
            var allowed = AllowedWhilePasswordMustChange.Any(a =>
                string.Equals(a.Method, http.Request.Method, StringComparison.OrdinalIgnoreCase) && string.Equals(a.Path, path, StringComparison.OrdinalIgnoreCase));
            if (!allowed)
            {
                await Results.Problem("Choose your own password first (Settings).", statusCode: StatusCodes.Status403Forbidden).ExecuteAsync(http);
                return;
            }
        }
        await next();
    });

    /// <summary>
    /// Runs on every authenticated request: the session ends when the user no longer exists or their stamp changed
    /// (password change or reset, sign out everywhere) or the account was disabled. One primary-key lookup per
    /// request, which also notes whether the password must still be changed.
    /// </summary>
    public static async Task ValidateSessionAsync(CookieValidatePrincipalContext context)
    {
        var principal = context.Principal;
        var stamp = principal?.FindFirst(SessionStampClaim)?.Value;
        var ok = false;
        if (principal is not null && stamp is not null && Guid.TryParse(principal.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var id))
        {
            var db = context.HttpContext.RequestServices.GetRequiredService<HauntOpsDbContext>();
            var mustChange = await db.Users.AsNoTracking().Where(u => u.Id == id && u.SessionStamp == stamp && !u.IsDisabled)
                .Select(u => (bool?)u.MustChangePassword).FirstOrDefaultAsync(context.HttpContext.RequestAborted);
            ok = mustChange is not null;
            if (mustChange == true) context.HttpContext.Items[MustChangePasswordItem] = true;
        }
        if (!ok)
        {
            context.RejectPrincipal();
            await context.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        }
    }

    public static Task SignInAsync(HttpContext http, User user)
    {
        var identity = new ClaimsIdentity(
            [
                new Claim(ClaimTypes.NameIdentifier, user.Id.ToString()),
                new Claim(ClaimTypes.Email, user.Email),
                new Claim(ClaimTypes.Name, user.DisplayName),
                new Claim(SessionStampClaim, user.SessionStamp)
            ],
            CookieAuthenticationDefaults.AuthenticationScheme);
        return http.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, new ClaimsPrincipal(identity));
    }
}
