using System.Security.Claims;
using System.Text.Encodings.Web;
using HauntOps.Api.Ingestion;
using HauntOps.Domain;
using HauntOps.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace HauntOps.Api.Auth;

/// <summary>
/// Personal API keys: "Authorization: Bearer hok_…". A policy scheme sends such requests to the key handler and every
/// other request to the session cookie, so project tokens and alert tokens (checked by their own endpoints) are unaffected.
/// </summary>
public static class ApiKeyAuthentication
{
    public const string Scheme = "ApiKey";
    public const string SelectorScheme = "SessionOrApiKey";
    public const string TokenPrefix = "hok_";
    public const string AuthClaim = "hauntops:auth";
    public const string ScopeClaim = "hauntops:scope";
    public const string AuthClaimValue = "api-key";

    // Account, sign-in, setup and user management (including administrator actions under /users), and the live-update
    // hub, whose connections would outlive a revoked key. RequireAdmin also refuses keys, for routes added later.
    private static readonly string[] BlockedPrefixes =
        ["/api/v1/admin", "/api/v1/account", "/api/v1/setup", "/api/v1/auth", "/api/v1/users", "/api/hubs"];

    public static bool HasKey(HttpRequest request) =>
        request.Headers.Authorization.ToString() is var h && h.StartsWith("Bearer " + TokenPrefix, StringComparison.Ordinal);

    public static AuthenticationBuilder AddApiKeys(this AuthenticationBuilder builder) => builder
        .AddScheme<AuthenticationSchemeOptions, ApiKeyHandler>(Scheme, null)
        .AddPolicyScheme(SelectorScheme, null, o =>
            o.ForwardDefaultSelector = http => HasKey(http.Request) ? Scheme : CookieAuthenticationDefaults.AuthenticationScheme);

    public static bool IsApiKey(this ClaimsPrincipal user) => user.FindFirstValue(AuthClaim) == AuthClaimValue;

    /// <summary>
    /// Runs after authentication. A key never reaches account, administration, setup or sign-in routes (except reading who
    /// it belongs to), and a read key only reads.
    /// </summary>
    public static IApplicationBuilder UseApiKeyRules(this IApplicationBuilder app) => app.Use(async (http, next) =>
    {
        if (http.User.IsApiKey())
        {
            var path = (http.Request.Path.Value ?? "").ToLowerInvariant().TrimEnd('/');
            var method = http.Request.Method;
            var readOnly = HttpMethods.IsGet(method) || HttpMethods.IsHead(method);
            var blocked = BlockedPrefixes.Any(p => path == p || path.StartsWith(p + "/", StringComparison.Ordinal))
                          && !(path == "/api/v1/auth/me" && readOnly);
            string? problem = blocked ? "API keys cannot be used here; sign in to HauntOps instead."
                : !readOnly && http.User.FindFirstValue(ScopeClaim) != ApiKeyScopes.Write ? "This API key can only read." : null;
            if (problem is not null)
            {
                await Results.Problem(problem, statusCode: StatusCodes.Status403Forbidden).ExecuteAsync(http);
                return;
            }
        }
        await next();
    });
}

public sealed class ApiKeyHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder,
    HauntOpsDbContext db) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    private static readonly TimeSpan UsageWriteInterval = TimeSpan.FromMinutes(1);

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!ApiKeyAuthentication.HasKey(Request)) return AuthenticateResult.NoResult();
        var token = Request.Headers.Authorization.ToString()["Bearer ".Length..].Trim();
        var hash = IngestionCredentials.Hash(token);
        var now = DateTimeOffset.UtcNow;
        var row = await db.ApiKeys.AsNoTracking()
            .Where(k => k.TokenHash == hash && k.RevokedAt == null && (k.ExpiresAt == null || k.ExpiresAt > now))
            .Join(db.Users.Where(u => !u.IsDisabled), k => k.UserId, u => u.Id,
                (k, u) => new { KeyId = k.Id, k.Scope, k.LastUsedAt, UserId = u.Id, u.Email, u.DisplayName })
            .FirstOrDefaultAsync(Context.RequestAborted);
        if (row is null) return AuthenticateResult.Fail("The API key is unknown, revoked or expired.");

        if (row.LastUsedAt is null || now - row.LastUsedAt > UsageWriteInterval)
            await db.ApiKeys.Where(k => k.Id == row.KeyId).ExecuteUpdateAsync(s => s.SetProperty(k => k.LastUsedAt, now), Context.RequestAborted);

        var identity = new ClaimsIdentity(
        [
            new Claim(ClaimTypes.NameIdentifier, row.UserId.ToString()),
            new Claim(ClaimTypes.Email, row.Email),
            new Claim(ClaimTypes.Name, row.DisplayName),
            new Claim(ApiKeyAuthentication.AuthClaim, ApiKeyAuthentication.AuthClaimValue),
            new Claim(ApiKeyAuthentication.ScopeClaim, row.Scope),
        ], ApiKeyAuthentication.Scheme);
        return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), ApiKeyAuthentication.Scheme));
    }
}
