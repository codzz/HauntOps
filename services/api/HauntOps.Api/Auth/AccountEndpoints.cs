using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using HauntOps.Api.Approvals;
using HauntOps.Api.Lists;
using HauntOps.Api.Realtime;
using HauntOps.Domain;
using HauntOps.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace HauntOps.Api.Auth;

public record SetupRequest(string? Token, string? Email, string? DisplayName, string? Password);
public record CreateUserRequest(string? Email, string? DisplayName, string? Password, bool IsAdmin);
public record ChangePasswordRequest(string? CurrentPassword, string? NewPassword);
public record AdminUserDto(Guid Id, string Email, string DisplayName, bool IsAdmin, DataOrigin Origin, DateTimeOffset CreatedAt,
    bool IsDisabled, bool MustChangePassword, bool MfaEnabled = false, bool HasPassword = true);

/// <summary>Null fields are left unchanged.</summary>
public record UpdateUserRequest(string? DisplayName, bool? IsAdmin, bool? Disabled, string? Email = null);

public record ResetPasswordRequest(string? Password);

/// <summary>First-run setup, user management (admins) and password changes.</summary>
public static class AccountEndpoints
{
    // Arbitrary constant that serialises concurrent setup requests in PostgreSQL.
    private const long SetupLockKey = 0x4841_554E_5453_4554; // "HAUNTSET"
    // Serialises changes to administrator roles and disabled flags.
    private const long AdminLockKey = 0x4841_554E_5441_444D; // "HAUNTADM"

    private const int MaxUserPageSize = 100;

    /// <summary>
    /// Sort allow-list for <c>GET /api/v1/users</c>. Every order ends with email, then id (emails are stored lower case
    /// and unique), so paging is a partition. Role sorts administrators first by default.
    /// </summary>
    private static readonly IReadOnlyList<SortOption<User>> UserSorts =
    [
        new("email", false, (q, desc) => q.OrderByDirection(u => u.Email, desc).ThenBy(u => u.Id)),
        new("name", false, (q, desc) => Tiebreak(q.OrderByDirection(u => u.DisplayName.ToLower(), desc))),
        new("role", true, (q, desc) => Tiebreak(q.OrderByDirection(u => u.IsAdmin, desc))),
        new("createdAt", true, (q, desc) => Tiebreak(q.OrderByDirection(u => u.CreatedAt, desc)))
    ];

    private static IOrderedQueryable<User> Tiebreak(IOrderedQueryable<User> query) => query.ThenBy(u => u.Email).ThenBy(u => u.Id);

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
            Audit.Record(db, null, null, "setup.completed", "user", admin.Id, new { admin.Email });
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);

            await AuthEndpoints.SignInAsync(http, admin);
            return Results.Ok(AuthEndpoints.ToDto(admin));
        }).RequireRateLimiting("auth");

        var users = app.MapGroup("/api/v1/users").RequireAdmin();

        // Without take every user is returned, as before; with take the page is at most MaxUserPageSize.
        users.MapGet("/", async (int? skip, int? take, string? sort, string? dir, HttpResponse response, HauntOpsDbContext db, CancellationToken ct) =>
        {
            if (!ListQuery.TryParse(skip, take, sort, dir, defaultTake: null, maxTake: MaxUserPageSize, UserSorts, UserSorts[0],
                    out var list, out var problem))
                return problem!;
            ListQuery.SetTotal(response, await db.Users.CountAsync(ct));
            var ordered = list.Sort.Order(db.Users, list.Descending).Skip(list.Skip);
            var rows = await (list.Take is { } t ? ordered.Take(t) : ordered)
                .Select(u => new AdminUserDto(u.Id, u.Email, u.DisplayName, u.IsAdmin, u.Origin, u.CreatedAt, u.IsDisabled, u.MustChangePassword,
                    u.TotpEnabledAt != null, u.PasswordHash != ""))
                .ToListAsync(ct);
            return Results.Ok(rows);
        });

        users.MapPost("/", async (CreateUserRequest request, ClaimsPrincipal principal, HauntOpsDbContext db, IPasswordHasher<User> hasher, CancellationToken ct) =>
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
            // The administrator chose this password, so the user replaces it at the first sign-in.
            user.MustChangePassword = true;
            db.Users.Add(user);
            Audit.Record(db, principal, null, "user.created", "user", user.Id, new { user.Email, user.IsAdmin });
            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException ex) when (ex.InnerException is Npgsql.PostgresException { SqlState: Npgsql.PostgresErrorCodes.UniqueViolation })
            {
                return Results.Problem("A user with this email already exists.", statusCode: StatusCodes.Status409Conflict);
            }
            return Results.Created($"/api/v1/users/{user.Id}", ToAdminDto(user));
        }).RequireRateLimiting("actions");

        users.MapPatch("/{id:guid}", async (Guid id, UpdateUserRequest request, ClaimsPrincipal principal, HauntOpsDbContext db,
            ConnectionRegistry connections, CancellationToken ct) =>
        {
            var callerId = principal.GetUserId();
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            // Serialises administrator changes, so two admins cannot demote or disable each other into "no administrator".
            await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock({0})", [AdminLockKey], ct);
            var user = await db.Users.FirstOrDefaultAsync(u => u.Id == id, ct);
            if (user is null) return Results.NotFound();

            var errors = new Dictionary<string, string[]>();
            if (request.DisplayName is not null && AccountRules.DisplayNameError(request.DisplayName) is { } nameError) errors["displayName"] = [nameError];
            var newEmail = request.Email is null ? null : AccountRules.NormalizeEmail(request.Email);
            if (request.Email is not null && newEmail is null) errors["email"] = ["A valid email address is required."];
            if (errors.Count > 0) return Results.ValidationProblem(errors);
            if (newEmail is not null && newEmail != user.Email)
            {
                if (user.Origin == DataOrigin.Demo)
                    return Results.Problem("The demo account cannot be changed.", statusCode: StatusCodes.Status400BadRequest);
                if (await db.Users.AnyAsync(u => u.Email == newEmail && u.Id != id, ct))
                    return Results.Problem("Another account uses this email.", statusCode: StatusCodes.Status409Conflict);
            }
            if (id == callerId && (request.IsAdmin == false || request.Disabled == true))
                return Results.Problem("You cannot remove your own administrator role or disable your own account. Ask another administrator.",
                    statusCode: StatusCodes.Status409Conflict);
            var losesAdmin = user.IsAdmin && !user.IsDisabled && (request.IsAdmin == false || request.Disabled == true);
            if (losesAdmin && !await db.Users.AnyAsync(u => u.Id != id && u.IsAdmin && !u.IsDisabled, ct))
                return Results.Problem("HauntOps must keep at least one active administrator.", statusCode: StatusCodes.Status409Conflict);

            var changed = new List<string>();
            if (request.DisplayName is not null && request.DisplayName.Trim() != user.DisplayName) { user.DisplayName = request.DisplayName.Trim(); changed.Add("displayName"); }
            if (newEmail is not null && newEmail != user.Email) { user.Email = newEmail; changed.Add("email"); }
            if (request.IsAdmin is { } admin && admin != user.IsAdmin) { user.IsAdmin = admin; changed.Add(admin ? "madeAdmin" : "adminRemoved"); }
            var endSessions = false;
            if (request.Disabled is { } disabled && disabled != user.IsDisabled)
            {
                user.IsDisabled = disabled;
                changed.Add(disabled ? "disabled" : "enabled");
                if (disabled) { user.SessionStamp = Guid.NewGuid().ToString("N"); endSessions = true; }
            }
            if (changed.Count > 0)
            {
                Audit.Record(db, principal, null, "user.updated", "user", user.Id, new { user.Email, changed });
                await db.SaveChangesAsync(ct);
            }
            await tx.CommitAsync(ct);
            if (endSessions) connections.CloseUser(user.Id);
            return Results.Ok(ToAdminDto(user));
        }).RequireRateLimiting("actions");

        // For a user who forgot their password: the administrator sets a temporary one, every session of the user ends,
        // and the user must choose a new password at the next sign-in. Share the temporary password privately.
        users.MapPost("/{id:guid}/reset-password", async (Guid id, ResetPasswordRequest request, ClaimsPrincipal principal, HauntOpsDbContext db,
            IPasswordHasher<User> hasher, ConnectionRegistry connections, CancellationToken ct) =>
        {
            var user = await db.Users.FirstOrDefaultAsync(u => u.Id == id, ct);
            if (user is null) return Results.NotFound();
            if (user.Origin == DataOrigin.Demo)
                return Results.Problem("The demo account signs in without a password.", statusCode: StatusCodes.Status400BadRequest);
            if (id == principal.GetUserId())
                return Results.Problem("Change your own password in Settings, with your current password.", statusCode: StatusCodes.Status409Conflict);
            if (AccountRules.PasswordError(request.Password) is { } error)
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["password"] = [error] });
            user.PasswordHash = hasher.HashPassword(user, request.Password!);
            user.MustChangePassword = true;
            user.SessionStamp = Guid.NewGuid().ToString("N");
            Audit.Record(db, principal, null, "user.password_reset", "user", user.Id, new { user.Email });
            await db.SaveChangesAsync(ct);
            await ApiKeyEndpoints.RevokeAllAsync(db, user.Id, ct);
            connections.CloseUser(user.Id);
            return Results.Ok(ToAdminDto(user));
        }).RequireRateLimiting("actions");

        app.MapPost("/api/v1/auth/password", async (
            ChangePasswordRequest request, ClaimsPrincipal principal, HttpContext http, HauntOpsDbContext db, IPasswordHasher<User> hasher,
            ConnectionRegistry connections, CancellationToken ct) =>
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
            // A new password must be new: otherwise a password an administrator chose (and knows) would stay in use.
            if (request.NewPassword == request.CurrentPassword)
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["newPassword"] = ["Choose a password different from the current one."] });

            user.PasswordHash = hasher.HashPassword(user, request.NewPassword!);
            user.MustChangePassword = false;
            // A new stamp ends every other session of this user; this one gets a fresh cookie. Live connections are
            // closed too; this browser reconnects with the new cookie.
            user.SessionStamp = Guid.NewGuid().ToString("N");
            Audit.Record(db, principal, null, "user.password_changed", "user", user.Id);
            await db.SaveChangesAsync(ct);
            await ApiKeyEndpoints.RevokeAllAsync(db, user.Id, ct);
            connections.CloseUser(user.Id);
            await AuthEndpoints.SignInAsync(http, user);
            return Results.NoContent();
        }).RequireAuthorization().RequireRateLimiting("auth");
    }

    private static AdminUserDto ToAdminDto(User u) =>
        new(u.Id, u.Email, u.DisplayName, u.IsAdmin, u.Origin, u.CreatedAt, u.IsDisabled, u.MustChangePassword,
            u.TotpEnabledAt != null, u.PasswordHash != "");

    internal static User NewUser(string email, string displayName, string password, bool isAdmin, IPasswordHasher<User> hasher)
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
