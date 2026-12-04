using System.Security.Claims;
using HauntOps.Domain;
using HauntOps.Infrastructure.Persistence;
using HauntOps.Api.Seed;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace HauntOps.Api.Auth;

public record LoginRequest(string? Email, string? Password);

public record UserDto(Guid Id, string Email, string DisplayName, DataOrigin Origin, bool IsAdmin);

public static class AuthEndpoints
{
    public static void MapAuthEndpoints(this WebApplication app, string profile)
    {
        var group = app.MapGroup("/api/v1");

        // Anonymous: lets the web app know whether to offer the demo sign-in. Exposes no secrets.
        // modelMode says how investigations call models (replay or live); it never reveals whether or which key is set.
        var modelMode = (app.Configuration["HAUNTOPS_MODEL_MODE"] ?? "replay").Trim().ToLowerInvariant() == "live" ? "live" : "replay";
        group.MapGet("/config", () => new { profile, demoMode = profile == "demo", modelMode });

        var auth = group.MapGroup("/auth").RequireRateLimiting("auth");

        auth.MapPost("/login", async (LoginRequest request, HttpContext http, HauntOpsDbContext db,
            IPasswordHasher<User> hasher, LoginThrottle throttle, CancellationToken ct) =>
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
            // Always run the hasher so unknown emails and wrong passwords take similar time.
            var hash = user?.PasswordHash ?? hasher.HashPassword(new User(), Guid.NewGuid().ToString("N"));
            var result = hasher.VerifyHashedPassword(user ?? new User(), hash, request.Password);
            if (user is null || result == PasswordVerificationResult.Failed)
            {
                throttle.Failed(email);
                return Results.Problem("Invalid email or password.", statusCode: StatusCodes.Status401Unauthorized);
            }

            throttle.Succeeded(email);
            await SignInAsync(http, user);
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
    }

    public const string SessionStampClaim = "hauntops:session-stamp";

    public static UserDto ToDto(User u) => new(u.Id, u.Email, u.DisplayName, u.Origin, u.IsAdmin);

    /// <summary>
    /// Runs on every authenticated request: the session ends when the user no longer exists or their stamp changed
    /// (password change). One primary-key lookup per request.
    /// </summary>
    public static async Task ValidateSessionAsync(CookieValidatePrincipalContext context)
    {
        var principal = context.Principal;
        var stamp = principal?.FindFirst(SessionStampClaim)?.Value;
        var ok = false;
        if (principal is not null && stamp is not null && Guid.TryParse(principal.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var id))
        {
            var db = context.HttpContext.RequestServices.GetRequiredService<HauntOpsDbContext>();
            ok = await db.Users.AsNoTracking().AnyAsync(u => u.Id == id && u.SessionStamp == stamp, context.HttpContext.RequestAborted);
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
