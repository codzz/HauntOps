using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using HauntOps.Domain;
using HauntOps.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace HauntOps.Api.Auth;

public record SetupRequest(string? Token, string? Email, string? DisplayName, string? Password);
public record CreateUserRequest(string? Email, string? DisplayName, string? Password, bool IsAdmin);
public record ChangePasswordRequest(string? CurrentPassword, string? NewPassword);
public record AdminUserDto(Guid Id, string Email, string DisplayName, bool IsAdmin, DataOrigin Origin, DateTimeOffset CreatedAt);

/// <summary>First-run setup, user management (admins) and password changes.</summary>
public static class AccountEndpoints
{
    // Arbitrary constant that serialises concurrent setup requests in PostgreSQL.
    private const long SetupLockKey = 0x4841_554E_5453_4554; // "HAUNTSET"

    public static void MapAccountEndpoints(this WebApplication app)
    {
        var configuredToken = app.Configuration["HAUNTOPS_SETUP_TOKEN"];
        var setupEnabled = !string.IsNullOrWhiteSpace(configuredToken) && !configuredToken.Contains("CHANGE_ME", StringComparison.Ordinal);

        var setup = app.MapGroup("/api/v1/setup");

        setup.MapGet("/status", async (HauntOpsDbContext db, CancellationToken ct) =>
        {
            if (await db.Users.AnyAsync(u => u.IsAdmin, ct)) return Results.Ok(new { status = "complete" });
            return Results.Ok(new { status = setupEnabled ? "open" : "disabled" });
        });

        setup.MapPost("/", async (SetupRequest request, HttpContext http, HauntOpsDbContext db, IPasswordHasher<User> hasher, CancellationToken ct) =>
        {
            if (!setupEnabled)
                return Results.Problem("First-run setup is disabled. Set HAUNTOPS_SETUP_TOKEN in .env and restart the API.",
                    statusCode: StatusCodes.Status403Forbidden);
            if (!TokensMatch(request.Token, configuredToken!))
                return Results.Problem("The setup token is not correct.", statusCode: StatusCodes.Status403Forbidden);

            var email = AccountRules.NormalizeEmail(request.Email);
            var errors = new Dictionary<string, string[]>();
            if (email is null) errors["email"] = ["A valid email address is required."];
            if (AccountRules.DisplayNameError(request.DisplayName) is { } nameError) errors["displayName"] = [nameError];
            if (AccountRules.PasswordError(request.Password) is { } passwordError) errors["password"] = [passwordError];
            if (errors.Count > 0) return Results.ValidationProblem(errors);

            await using var tx = await db.Database.BeginTransactionAsync(ct);
            // Concurrent setup requests queue on this lock, so at most one first administrator is created.
            await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock({0})", [SetupLockKey], ct);
            if (await db.Users.AnyAsync(u => u.IsAdmin, ct))
                return Results.Problem("Setup is already complete. Sign in with the administrator account.", statusCode: StatusCodes.Status409Conflict);
            if (await db.Users.AnyAsync(u => u.Email == email, ct))
                return Results.Problem("A user with this email already exists.", statusCode: StatusCodes.Status409Conflict);

            var admin = NewUser(email!, request.DisplayName!, request.Password!, isAdmin: true, hasher);
            db.Users.Add(admin);
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);

            await AuthEndpoints.SignInAsync(http, admin);
            return Results.Ok(AuthEndpoints.ToDto(admin));
        }).RequireRateLimiting("auth");

        var users = app.MapGroup("/api/v1/users").RequireAdmin();

        users.MapGet("/", async (HauntOpsDbContext db, CancellationToken ct) =>
            (await db.Users.OrderBy(u => u.Email).ToListAsync(ct))
                .Select(u => new AdminUserDto(u.Id, u.Email, u.DisplayName, u.IsAdmin, u.Origin, u.CreatedAt)));

        users.MapPost("/", async (CreateUserRequest request, HauntOpsDbContext db, IPasswordHasher<User> hasher, CancellationToken ct) =>
        {
            var email = AccountRules.NormalizeEmail(request.Email);
            var errors = new Dictionary<string, string[]>();
            if (email is null) errors["email"] = ["A valid email address is required."];
            if (AccountRules.DisplayNameError(request.DisplayName) is { } nameError) errors["displayName"] = [nameError];
            if (AccountRules.PasswordError(request.Password) is { } passwordError) errors["password"] = [passwordError];
            if (errors.Count > 0) return Results.ValidationProblem(errors);
            if (await db.Users.AnyAsync(u => u.Email == email, ct))
                return Results.Problem("A user with this email already exists.", statusCode: StatusCodes.Status409Conflict);

            var user = NewUser(email!, request.DisplayName!, request.Password!, request.IsAdmin, hasher);
            db.Users.Add(user);
            await db.SaveChangesAsync(ct);
            return Results.Created($"/api/v1/users/{user.Id}",
                new AdminUserDto(user.Id, user.Email, user.DisplayName, user.IsAdmin, user.Origin, user.CreatedAt));
        }).RequireRateLimiting("actions");

        app.MapPost("/api/v1/auth/password", async (
            ChangePasswordRequest request, ClaimsPrincipal principal, HttpContext http, HauntOpsDbContext db, IPasswordHasher<User> hasher, CancellationToken ct) =>
        {
            var user = await db.Users.FirstOrDefaultAsync(u => u.Id == principal.GetUserId(), ct);
            if (user is null) return Results.Unauthorized();
            if (user.Origin == DataOrigin.Demo)
                return Results.Problem("The demo account signs in without a password and cannot set one.", statusCode: StatusCodes.Status400BadRequest);
            if (string.IsNullOrEmpty(request.CurrentPassword) ||
                hasher.VerifyHashedPassword(user, user.PasswordHash, request.CurrentPassword) == PasswordVerificationResult.Failed)
                // 400, not 401: the session is valid, only the confirmation is wrong.
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["currentPassword"] = ["The current password is not correct."] });
            if (AccountRules.PasswordError(request.NewPassword) is { } error)
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["newPassword"] = [error] });

            user.PasswordHash = hasher.HashPassword(user, request.NewPassword!);
            // A new stamp ends every other session of this user; this one gets a fresh cookie.
            user.SessionStamp = Guid.NewGuid().ToString("N");
            await db.SaveChangesAsync(ct);
            await AuthEndpoints.SignInAsync(http, user);
            return Results.NoContent();
        }).RequireAuthorization().RequireRateLimiting("auth");
    }

    private static User NewUser(string email, string displayName, string password, bool isAdmin, IPasswordHasher<User> hasher)
    {
        var user = new User
        {
            Id = Guid.NewGuid(), Email = email, DisplayName = displayName.Trim(), IsAdmin = isAdmin,
            Origin = DataOrigin.Live, CreatedAt = DateTimeOffset.UtcNow
        };
        user.PasswordHash = hasher.HashPassword(user, password);
        return user;
    }

    /// <summary>Constant-time comparison. Hashing first makes both inputs the same length.</summary>
    private static bool TokensMatch(string? supplied, string expected) =>
        supplied is not null &&
        CryptographicOperations.FixedTimeEquals(
            SHA256.HashData(Encoding.UTF8.GetBytes(supplied)),
            SHA256.HashData(Encoding.UTF8.GetBytes(expected)));
}
