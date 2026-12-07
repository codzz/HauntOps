using System.Net.Mail;
using HauntOps.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace HauntOps.Api.Auth;

/// <summary>Validation shared by setup, user creation and password changes.</summary>
public static class AccountRules
{
    public const int MinPasswordLength = 12;
    public const int MaxPasswordLength = 256;

    public static string? NormalizeEmail(string? email)
    {
        var trimmed = email?.Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(trimmed) || trimmed.Length > 320) return null;
        try
        {
            var parsed = new MailAddress(trimmed);
            return parsed.Address == trimmed && trimmed.Contains('@') ? trimmed : null;
        }
        catch (FormatException)
        {
            return null;
        }
    }

    public static string? PasswordError(string? password) =>
        password is null || password.Length < MinPasswordLength
            ? $"Password must be at least {MinPasswordLength} characters."
            : password.Length > MaxPasswordLength
                ? $"Password must be at most {MaxPasswordLength} characters."
                : null;

    public static string? DisplayNameError(string? name) =>
        string.IsNullOrWhiteSpace(name) ? "Display name is required."
        : name.Trim().Length > 200 ? "Display name must be 200 characters or fewer."
        : null;

    /// <summary>
    /// Adds an admin check to an endpoint or group. Admin status is read from the database on every
    /// request, so removing it takes effect immediately rather than at the next sign-in.
    /// </summary>
    public static TBuilder RequireAdmin<TBuilder>(this TBuilder builder) where TBuilder : IEndpointConventionBuilder
    {
        builder.RequireAuthorization();
        return builder.AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext;
            // Administration is for signed-in sessions only, never for API keys (even an administrator's).
            if (http.User.IsApiKey())
                return Results.Problem("API keys cannot be used here; sign in to HauntOps instead.", statusCode: StatusCodes.Status403Forbidden);
            var db = http.RequestServices.GetRequiredService<HauntOpsDbContext>();
            var userId = http.User.GetUserId();
            var isAdmin = await db.Users.AnyAsync(u => u.Id == userId && u.IsAdmin, http.RequestAborted);
            return isAdmin
                ? await next(context)
                : Results.Problem("Administrator access is required.", statusCode: StatusCodes.Status403Forbidden);
        });
    }
}
